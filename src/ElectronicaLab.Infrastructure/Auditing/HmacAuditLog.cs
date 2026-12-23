using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Auditing;

/// <summary>
/// Registro de auditoría solo inserción, encadenado con HMAC-SHA256 (ADR 0006): cada entrada firma sus campos y el hash
/// de la anterior con la clave <c>audit-hmac-key</c> (DPAPI). Usa su propio contexto para no depender del caso de uso.
/// Tras cada escritura se guarda fuera de la BD un ancla firmada (último Id y hash, HMAC con la clave de auditoría y
/// cifrada con DPAPI en <c>secrets\audit-anchor.bin</c>), de modo que también se detecta el truncado del final (QA-003).
/// </summary>
public sealed partial class HmacAuditLog : IAuditLog, IDisposable
{
    /// <summary>Entradas leídas por lote al verificar la cadena.</summary>
    public const int VerificationBatchSize = 500;

    /// <summary>Máximo de filas por consulta.</summary>
    public const int MaxQueryTake = 500;

    // Separador de campos que no aparece en textos normales; evita ambigüedades al concatenar.
    private const char FieldSeparator = '\u001F';

    private readonly IDbContextFactory<ElectronicaLabDbContext> _contextFactory;
    private readonly ISecretStore _secretStore;
    private readonly ISessionService _sessionService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<HmacAuditLog> _logger;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    /// <summary>Crea el registro.</summary>
    /// <param name="contextFactory">Fábrica de contextos.</param>
    /// <param name="secretStore">Almacén de la clave HMAC.</param>
    /// <param name="sessionService">Sesión (las consultas son solo para administradores).</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="logger">Log técnico.</param>
    public HmacAuditLog(
        IDbContextFactory<ElectronicaLabDbContext> contextFactory,
        ISecretStore secretStore,
        ISessionService sessionService,
        TimeProvider timeProvider,
        ILogger<HmacAuditLog> logger)
    {
        _contextFactory = contextFactory;
        _secretStore = secretStore;
        _sessionService = sessionService;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task WriteAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        try
        {
            // No se usa el token del llamador para la escritura: auditar no debe perderse porque se cerró una ventana.
            await WriteCoreAsync([auditEvent]).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Contrato: un fallo al auditar se registra y NO interrumpe el flujo del usuario.
            LogWriteFailed(ex, auditEvent.EventType);
        }
    }

    /// <inheritdoc />
    public async Task WriteRequiredAsync(IReadOnlyList<AuditEvent> auditEvents, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvents);
        if (auditEvents.Count == 0)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await WriteCoreAsync(auditEvents).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Límite de la capa: cualquier fallo de la BD o de la clave llega al llamador como AuditWriteException
            // (con la causa), para que pueda deshacer la operación que no quedó auditada.
            LogWriteFailed(ex, auditEvents[0].EventType);
            throw new AuditWriteException("No se pudo escribir en el registro de auditoría.", ex);
        }
    }

    /// <summary>
    /// Escribe los eventos encadenados en una sola llamada a <c>SaveChanges</c> (una transacción: todos o ninguno) y después
    /// actualiza el ancla. Un fallo del ancla solo se registra: la cadena puede ir por delante del ancla (ver
    /// <see cref="VerifyAgainstAnchor"/>), y las entradas ya están escritas.
    /// </summary>
    private async Task WriteCoreAsync(IReadOnlyList<AuditEvent> auditEvents)
    {
        await _writeGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            byte[] key = await _secretStore.GetOrCreateKeyAsync(SecretNames.AuditHmacKey, CancellationToken.None).ConfigureAwait(false);
            await using ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(CancellationToken.None).ConfigureAwait(false);
            string previousHash = await context.AuditEntries
                .AsNoTracking()
                .OrderByDescending(entry => entry.Id)
                .Select(entry => entry.Hash)
                .FirstOrDefaultAsync(CancellationToken.None)
                .ConfigureAwait(false) ?? string.Empty;

            DateTimeOffset timestamp = _timeProvider.GetUtcNow();
            string machine = Truncate(Environment.MachineName, AuditEntryConfiguration.MachineNameMaxLength) ?? string.Empty;
            AuditEntry? last = null;
            foreach (AuditEvent auditEvent in auditEvents)
            {
                ArgumentNullException.ThrowIfNull(auditEvent);
                var entry = new AuditEntry
                {
                    TimestampUtc = timestamp,
                    EventType = auditEvent.EventType,
                    UserId = auditEvent.UserId,
                    UserName = Truncate(auditEvent.UserName, AuditEntryConfiguration.UserNameMaxLength),
                    ActorUserId = auditEvent.ActorUserId,
                    Detail = Truncate(auditEvent.Detail, AuditEntryConfiguration.DetailMaxLength),
                    MachineName = machine,
                    PreviousHash = previousHash,
                };
                entry.Hash = ComputeHash(key, entry);
                context.AuditEntries.Add(entry);
                previousHash = entry.Hash;
                last = entry;
            }

            await context.SaveChangesAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                await _secretStore.SetAsync(SecretNames.AuditAnchor, AuditAnchor.Create(key, last!.Id, last.Hash), CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                LogAnchorWriteFailed(ex);
            }
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AuditRecord>> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!_sessionService.IsInRole(UserRole.Administrator))
        {
            throw new UnauthorizedAccessException("Solo un administrador puede consultar la auditoría.");
        }

        await using ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        IQueryable<AuditEntry> entries = context.AuditEntries.AsNoTracking();
        if (query.FromUtc is { } from)
        {
            entries = entries.Where(entry => entry.TimestampUtc >= from);
        }

        if (query.ToUtc is { } to)
        {
            entries = entries.Where(entry => entry.TimestampUtc < to);
        }

        if (query.EventType is { } eventType)
        {
            entries = entries.Where(entry => entry.EventType == eventType);
        }

        return await entries
            .OrderByDescending(entry => entry.Id)
            .Skip(Math.Max(query.Skip, 0))
            .Take(Math.Clamp(query.Take, 1, MaxQueryTake))
            .Select(entry => new AuditRecord(entry.Id, entry.TimestampUtc, entry.EventType, entry.UserName, entry.Detail, entry.MachineName))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<AuditChainVerification> VerifyChainAsync(CancellationToken cancellationToken = default)
    {
        byte[] key = await _secretStore.GetOrCreateKeyAsync(SecretNames.AuditHmacKey, cancellationToken).ConfigureAwait(false);
        string? anchorText = await _secretStore.GetAsync(SecretNames.AuditAnchor, cancellationToken).ConfigureAwait(false);
        AuditAnchor? anchor = AuditAnchor.TryParse(key, anchorText);
        if (anchorText is not null && anchor is null)
        {
            LogAnchorInvalid();
            return new AuditChainVerification(false, null, 0);
        }

        await using ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        bool anchorSeen = false;
        string expectedPrevious = string.Empty;
        long lastId = 0;
        long checkedCount = 0;
        while (true)
        {
            List<AuditEntry> batch = await context.AuditEntries
                .AsNoTracking()
                .Where(entry => entry.Id > lastId)
                .OrderBy(entry => entry.Id)
                .Take(VerificationBatchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            if (batch.Count == 0)
            {
                return VerifyAgainstAnchor(anchor, anchorSeen, lastId, checkedCount);
            }

            foreach (AuditEntry entry in batch)
            {
                if (!string.Equals(entry.PreviousHash, expectedPrevious, StringComparison.Ordinal) || !HashMatches(key, entry))
                {
                    LogChainBroken(entry.Id);
                    return new AuditChainVerification(false, entry.Id, checkedCount);
                }

                checkedCount++;
                expectedPrevious = entry.Hash;
                lastId = entry.Id;
                if (anchor is not null && entry.Id == anchor.LastId)
                {
                    if (!string.Equals(entry.Hash, anchor.LastHash, StringComparison.Ordinal))
                    {
                        LogChainBroken(entry.Id);
                        return new AuditChainVerification(false, entry.Id, checkedCount);
                    }

                    anchorSeen = true;
                }
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => _writeGate.Dispose();

    /// <summary>
    /// Compara el final de la cadena con el ancla. La BD puede ir por delante del ancla (corte entre guardar la entrada y
    /// el ancla), pero nunca por detrás: eso es un truncado. Sin ancla solo es válida una cadena vacía.
    /// </summary>
    private AuditChainVerification VerifyAgainstAnchor(AuditAnchor? anchor, bool anchorSeen, long lastId, long checkedCount)
    {
        bool intact = anchor is null ? checkedCount == 0 : anchorSeen;
        if (!intact)
        {
            LogTruncated(anchor?.LastId ?? 0, lastId);
            return new AuditChainVerification(false, anchor?.LastId, checkedCount);
        }

        return new AuditChainVerification(true, null, checkedCount);
    }

    /// <summary>Calcula el HMAC de una entrada (campos + hash anterior). Expuesto para pruebas.</summary>
    /// <param name="key">Clave HMAC.</param>
    /// <param name="entry">Entrada.</param>
    /// <returns>HMAC en Base64.</returns>
    internal static string ComputeHash(byte[] key, AuditEntry entry)
    {
        string canonical = string.Join(
            FieldSeparator,
            entry.TimestampUtc.UtcTicks.ToString(CultureInfo.InvariantCulture),
            entry.EventType.ToString(),
            entry.UserId?.ToString("D") ?? string.Empty,
            entry.UserName ?? string.Empty,
            entry.ActorUserId?.ToString("D") ?? string.Empty,
            entry.Detail ?? string.Empty,
            entry.MachineName,
            entry.PreviousHash);
        return Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical)));
    }

    private static bool HashMatches(byte[] key, AuditEntry entry)
    {
        byte[] expected = Convert.FromBase64String(ComputeHash(key, entry));
        byte[] stored;
        try
        {
            stored = Convert.FromBase64String(entry.Hash);
        }
        catch (FormatException)
        {
            return false;
        }

        return stored.Length == expected.Length && CryptographicOperations.FixedTimeEquals(stored, expected);
    }

    private static string? Truncate(string? value, int maxLength) =>
        value is null || value.Length <= maxLength ? value : value[..maxLength];

    [LoggerMessage(Level = LogLevel.Error, Message = "No se pudo escribir el evento de auditoría {EventType}.")]
    private partial void LogWriteFailed(Exception exception, AuditEventType eventType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Las entradas de auditoría se escribieron, pero no se pudo actualizar el ancla.")]
    private partial void LogAnchorWriteFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Faltan entradas de auditoría: el ancla apunta a la entrada {AnchorId} y la última en la BD es {LastId}.")]
    private partial void LogTruncated(long anchorId, long lastId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "El ancla de la cadena de auditoría no es válida (manipulada o de otra instalación).")]
    private partial void LogAnchorInvalid();

    [LoggerMessage(Level = LogLevel.Warning, Message = "La cadena de auditoría está rota en la entrada {EntryId}.")]
    private partial void LogChainBroken(long entryId);
}
