using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Domain.Auditing;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>
/// Caso de uso «Configuración de patrones» (ver <see cref="IInstrumentLibraryService"/>). Los guardados se serializan.
/// Cada campo cambiado se audita por separado (<see cref="AuditEventType.InstrumentLibraryChanged"/>, porque el detalle de
/// una entrada es corto) y la firma con su motivo en otra entrada (<see cref="AuditEventType.ElectronicSignatureApplied"/>);
/// todas se escriben en una sola transacción. Si la auditoría falla, el archivo vuelve a su estado anterior (QA2-002).
/// </summary>
public sealed partial class InstrumentLibraryService : IInstrumentLibraryService, IDisposable
{
    /// <summary>Mensaje de la excepción cuando no hay sesión (para mostrarlo tal cual al usuario).</summary>
    public const string SessionEndedMessage = "Tu sesión ha terminado. Vuelve a iniciar sesión para guardar los cambios.";

    /// <summary>Mensaje de la excepción cuando la firma no sirve (para mostrarlo tal cual al usuario).</summary>
    public const string InvalidSignatureMessage = "La firma electrónica no es válida o caducó. Vuelve a guardar y escribe tu contraseña cuando se pida.";

    /// <summary>Operación firmada al guardar.</summary>
    public const string SaveMeaning = "Guardar la biblioteca de instrumentos";

    /// <summary>Operación firmada al restaurar una copia.</summary>
    public const string RestoreMeaning = "Restaurar una copia de la biblioteca de instrumentos";

    /// <summary>Operación firmada al eliminar un instrumento (se guarda con <see cref="SaveAsync"/>; QA2-016).</summary>
    public const string DeleteMeaning = "Eliminar un instrumento de la biblioteca";

    /// <summary>Campo de auditoría que registra que se sustituyó un archivo no válido.</summary>
    public const string InvalidFileField = "Archivo";

    private readonly IInstrumentLibraryStore _store;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly ElectronicSignatureLedger _signatureLedger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<InstrumentLibraryService> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Entradas de un guardado que quedó escrito sin poder auditarse ni deshacerse; se reintentan en el siguiente guardado.
    private readonly List<AuditEvent> _pendingAudit = [];

    /// <summary>Crea el servicio.</summary>
    /// <param name="store">Archivo de la biblioteca.</param>
    /// <param name="sessionService">Usuario actual (quién guarda).</param>
    /// <param name="auditLog">Auditoría encadenada con HMAC.</param>
    /// <param name="signatureLedger">Firmas de un solo uso emitidas por <see cref="IElectronicSignatureService"/> (QA2-013).</param>
    /// <param name="timeProvider">Fecha de hoy (validación de fechas y de la firma).</param>
    /// <param name="logger">Log técnico.</param>
    public InstrumentLibraryService(
        IInstrumentLibraryStore store,
        ISessionService sessionService,
        IAuditLog auditLog,
        ElectronicSignatureLedger signatureLedger,
        TimeProvider timeProvider,
        ILogger<InstrumentLibraryService> logger)
    {
        ArgumentNullException.ThrowIfNull(signatureLedger);
        _store = store;
        _signatureLedger = signatureLedger;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<InstrumentLibraryChangedEventArgs>? LibraryChanged;

    /// <inheritdoc />
    public Task<InstrumentLibraryLoadResult> LoadAsync(CancellationToken cancellationToken = default) => _store.LoadAsync(cancellationToken);

    /// <inheritdoc />
    public IReadOnlyList<string> Validate(BibliotecaInstrumentos library) =>
        InstrumentLibraryValidator.Validate(library, _timeProvider.GetLocalNow().DateTime);

    /// <inheritdoc />
    public Task<InstrumentLibrarySaveResult> SaveAsync(BibliotecaInstrumentos library, ElectronicSignature signature, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        UserSession session = RequireSignature(signature, SaveMeaning, DeleteMeaning);
        return SaveCoreAsync(library, session, signature, signature.Meaning, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<InstrumentLibraryBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default) =>
        _store.ListBackupsAsync(cancellationToken);

    /// <inheritdoc />
    public async Task<InstrumentLibraryRestorePreview> PreviewRestoreAsync(InstrumentLibraryBackupInfo backup, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        InstrumentLibraryParseResult content = await _store.LoadBackupAsync(backup.Id, cancellationToken).ConfigureAwait(false);
        if (content.Library is null)
        {
            return new InstrumentLibraryRestorePreview(backup, [], [.. content.FatalProblems.Select(problem => "La copia no es válida: " + problem)], content.Corrections);
        }

        BibliotecaInstrumentos candidate = Normalize(content.Library);
        InstrumentLibraryLoadResult current = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<InstrumentLibraryChange> changes = CompareWithCurrent(current, candidate);
        return new InstrumentLibraryRestorePreview(backup, changes, Validate(candidate), content.Corrections);
    }

    /// <inheritdoc />
    public async Task<InstrumentLibrarySaveResult> RestoreAsync(InstrumentLibraryBackupInfo backup, ElectronicSignature signature, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backup);
        UserSession session = RequireSignature(signature, RestoreMeaning);
        InstrumentLibraryParseResult content = await _store.LoadBackupAsync(backup.Id, cancellationToken).ConfigureAwait(false);
        if (content.Library is null)
        {
            return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Rejected, [], [.. content.FatalProblems.Select(problem => "La copia no es válida: " + problem)]);
        }

        string meaning = string.Create(
            CultureInfo.InvariantCulture,
            $"{RestoreMeaning} ({backup.Id}, {backup.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss})");
        return await SaveCoreAsync(content.Library, session, signature, meaning, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>
    /// Copia normalizada: códigos sin espacios sobrantes, sin entradas vacías y puntos de certificado ordenados por caudal
    /// (patrones) o por indicación (auxiliares), que es como los usan la interpolación y el ajuste.
    /// </summary>
    /// <param name="library">Biblioteca.</param>
    /// <returns>Copia independiente.</returns>
    public static BibliotecaInstrumentos Normalize(BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(library);
        BibliotecaInstrumentos copy = library.Clonar();
        copy.Patrones ??= [];
        copy.Auxiliares ??= [];
        copy.Patrones.RemoveAll(standard => standard is null);
        copy.Auxiliares.RemoveAll(auxiliary => auxiliary is null);
        foreach (PatronFlujo standard in copy.Patrones)
        {
            standard.Codigo = (standard.Codigo ?? string.Empty).Trim();
            standard.PuntosCertificado = [.. (standard.PuntosCertificado ?? []).Where(point => point is not null).OrderBy(point => point.Caudal)];
        }

        foreach (InstrumentoAuxiliar auxiliary in copy.Auxiliares)
        {
            auxiliary.Codigo = (auxiliary.Codigo ?? string.Empty).Trim();
            auxiliary.Puntos = [.. (auxiliary.Puntos ?? []).Where(point => point is not null).OrderBy(point => point.Indicacion)];
        }

        return copy;
    }

    /// <summary>
    /// Cambios de la biblioteca guardada a <paramref name="candidate"/>, comparando las dos normalizadas: el orden de los
    /// puntos en el archivo no cuenta como cambio (QA2-006). Si el archivo guardado no era válido, sustituirlo también es un
    /// cambio que se audita aunque los datos coincidan con los de fábrica.
    /// </summary>
    private static List<InstrumentLibraryChange> CompareWithCurrent(InstrumentLibraryLoadResult current, BibliotecaInstrumentos candidate)
    {
        var changes = new List<InstrumentLibraryChange>(InstrumentLibraryChanges.Compare(Normalize(current.Library), candidate));
        if (current.UsedDefaultsBecauseInvalid)
        {
            changes.Insert(0, new InstrumentLibraryChange(
                InstrumentKind.Library,
                string.Empty,
                InvalidFileField,
                "no valido" + (current.QuarantineFileName is { } name ? $" (copia {name})" : string.Empty),
                "sustituido"));
        }

        return changes;
    }

    private async Task<InstrumentLibrarySaveResult> SaveCoreAsync(
        BibliotecaInstrumentos library,
        UserSession session,
        ElectronicSignature signature,
        string meaning,
        CancellationToken cancellationToken)
    {
        BibliotecaInstrumentos normalized = Normalize(library);
        IReadOnlyList<string> problems = Validate(normalized);
        if (problems.Count > 0)
        {
            return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Rejected, [], problems);
        }

        List<InstrumentLibraryChange> changes = [];
        bool fileChanged = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await FlushPendingAuditAsync().ConfigureAwait(false);
            InstrumentLibraryLoadResult current = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            changes = CompareWithCurrent(current, normalized);
            if (changes.Count == 0)
            {
                return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.NoChanges, [], []);
            }

            InstrumentLibraryWriteReceipt receipt = await _store.SaveAsync(normalized, session.UserName, cancellationToken).ConfigureAwait(false);
            fileChanged = true;
            List<AuditEvent> events = BuildAuditEvents(session, signature, meaning, changes);
            try
            {
                // Ya está escrito: la auditoría no se cancela a medias aunque el usuario cierre la ventana.
                await _auditLog.WriteRequiredAsync(events, CancellationToken.None).ConfigureAwait(false);
            }
            catch (AuditWriteException ex)
            {
                fileChanged = !await TryRevertAsync(receipt, events).ConfigureAwait(false);
                throw new InstrumentLibraryAuditException(reverted: !fileChanged, ex);
            }

            // Solo con la auditoría confirmada se borran las copias antiguas que sobran (QA2-014).
            await _store.CommitAsync(receipt, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            if (fileChanged)
            {
                // También cuando el archivo quedó cambiado sin auditoría: el asistente debe usar lo que hay en disco.
                RaiseLibraryChanged(changes);
            }
        }

        LogSaved(session.UserId, changes.Count);
        return new InstrumentLibrarySaveResult(InstrumentLibrarySaveStatus.Saved, changes, []);
    }

    /// <summary>
    /// Comprueba la sesión y la firma: del mismo usuario, reciente, emitida por el servicio de firma, no usada antes y
    /// hecha para esta operación (QA2-013). La firma queda consumida aunque después la operación no se complete.
    /// </summary>
    private UserSession RequireSignature(ElectronicSignature signature, params string[] acceptedMeanings)
    {
        UserSession session = _sessionService.Current
            ?? throw new UnauthorizedAccessException(SessionEndedMessage);
        TimeSpan age = _timeProvider.GetUtcNow() - (signature?.SignedUtc ?? DateTimeOffset.MinValue);
        if (signature is null || signature.UserId != session.UserId || age < TimeSpan.Zero || age > ElectronicSignatureRules.MaxAge
            || !_signatureLedger.TryConsume(signature, acceptedMeanings))
        {
            throw new UnauthorizedAccessException(InvalidSignatureMessage);
        }

        return session;
    }

    private static List<AuditEvent> BuildAuditEvents(UserSession session, ElectronicSignature signature, string meaning, List<InstrumentLibraryChange> changes)
    {
        var events = changes
            .Select(change => new AuditEvent(AuditEventType.InstrumentLibraryChanged, session.UserId, session.UserName, Detail: InstrumentLibraryChanges.Describe(change)))
            .ToList();
        string signed = string.Create(
            CultureInfo.InvariantCulture,
            $"firma: {meaning}; cambios={changes.Count}; motivo={signature.Reason ?? "-"}");
        events.Add(new AuditEvent(AuditEventType.ElectronicSignatureApplied, session.UserId, session.UserName, Detail: signed));
        return events;
    }

    /// <returns><c>true</c> si el archivo volvió a su estado anterior.</returns>
    private async Task<bool> TryRevertAsync(InstrumentLibraryWriteReceipt receipt, List<AuditEvent> events)
    {
        try
        {
            await _store.RevertAsync(receipt, CancellationToken.None).ConfigureAwait(false);
            LogRevertedAfterAuditFailure();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Doble fallo: el archivo quedó cambiado y sin auditar. Se guarda lo pendiente para el siguiente guardado.
            LogRevertFailed(ex);
            _pendingAudit.AddRange(events);
            return false;
        }
    }

    private async Task FlushPendingAuditAsync()
    {
        if (_pendingAudit.Count == 0)
        {
            return;
        }

        try
        {
            await _auditLog.WriteRequiredAsync([.. _pendingAudit], CancellationToken.None).ConfigureAwait(false);
            _pendingAudit.Clear();
        }
        catch (AuditWriteException ex)
        {
            throw new InstrumentLibraryAuditException(reverted: true, ex);
        }
    }

    private void RaiseLibraryChanged(IReadOnlyList<InstrumentLibraryChange> changes) =>
        LibraryChanged?.Invoke(this, new InstrumentLibraryChangedEventArgs(changes));

    [LoggerMessage(Level = LogLevel.Information, Message = "Biblioteca de instrumentos guardada por el usuario {UserId}: {ChangeCount} cambio(s) auditado(s).")]
    private partial void LogSaved(Guid userId, int changeCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "La auditoría falló al guardar la biblioteca de instrumentos; se restauró el archivo anterior.")]
    private partial void LogRevertedAfterAuditFailure();

    [LoggerMessage(Level = LogLevel.Critical, Message = "La auditoría falló al guardar la biblioteca de instrumentos y no se pudo restaurar el archivo anterior; los cambios quedan pendientes de auditar.")]
    private partial void LogRevertFailed(Exception exception);
}
