using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Email;

/// <summary>
/// Configuración SMTP en <c>smtp.json</c> (carpeta de datos) y contraseña de aplicación cifrada con DPAPI.
/// Guardar solo lo puede hacer un administrador y queda auditado. El archivo va firmado con HMAC (ADR 0007): si alguien lo
/// edita fuera de la app (p. ej. para desviar los códigos a su servidor) se rechaza y se audita (QA-001).
/// </summary>
public sealed partial class SmtpSettingsStore : ISmtpSettingsStore
{
    /// <summary>Longitud máxima del nombre del servidor.</summary>
    public const int MaxHostLength = 255;

    /// <summary>Puerto máximo válido.</summary>
    public const int MaxPort = 65535;

    /// <summary>Propósito del MAC de <c>smtp.json</c>.</summary>
    public const string IntegrityPurpose = "smtp-v1";

    private readonly StoragePaths _paths;
    private readonly ISecretStore _secretStore;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly ILogger<SmtpSettingsStore> _logger;
    private readonly ProtectedJsonFile<SmtpSettings> _file;
    private int _tamperAudited;

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="secretStore">Almacén DPAPI.</param>
    /// <param name="sessionService">Sesión (comprobación de rol).</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="logger">Log técnico.</param>
    public SmtpSettingsStore(StoragePaths paths, ISecretStore secretStore, ISessionService sessionService, IAuditLog auditLog, ILogger<SmtpSettingsStore> logger)
    {
        _paths = paths;
        _secretStore = secretStore;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _logger = logger;
        _file = new ProtectedJsonFile<SmtpSettings>(paths.SmtpSettingsPath, IntegrityPurpose, new IntegrityKeyProvider(secretStore));
    }

    /// <inheritdoc />
    public async Task<SmtpSettings?> GetAsync(CancellationToken cancellationToken = default)
    {
        (ProtectedFileState state, SmtpSettings? settings) = await _file.ReadAsync(cancellationToken).ConfigureAwait(false);
        switch (state)
        {
            case ProtectedFileState.Valid when settings is not null && Validate(settings).Count == 0:
                return settings;
            case ProtectedFileState.Unreadable:
                LogUnreadableFile();
                return null;
            case ProtectedFileState.Tampered:
                await ReportTamperingAsync(cancellationToken).ConfigureAwait(false);
                return null;
            default:
                return null;
        }
    }

    /// <summary>Estado de integridad de <c>smtp.json</c> (lo usa la verificación de arranque).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Estado del archivo.</returns>
    public async Task<ProtectedFileState> GetIntegrityStateAsync(CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken).ConfigureAwait(false)).State;

    /// <inheritdoc />
    public async Task SaveAsync(SmtpSettings settings, string? appPassword, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        UserSession? session = _sessionService.Current;
        if (session is null || session.Role != UserRole.Administrator)
        {
            throw new UnauthorizedAccessException("Solo un administrador puede cambiar la configuración del correo.");
        }

        IReadOnlyList<string> errors = Validate(settings);
        if (errors.Count > 0)
        {
            throw new ArgumentException(string.Join(" ", errors), nameof(settings));
        }

        SmtpSettings normalized = settings with
        {
            Host = settings.Host.Trim(),
            UserName = settings.UserName.Trim(),
            FromAddress = settings.FromAddress.Trim(),
            FromName = string.IsNullOrWhiteSpace(settings.FromName) ? MimeMessageFactory.DefaultFromName : settings.FromName.Trim(),
        };

        _paths.EnsureDataDirectory();
        await _file.WriteAsync(normalized, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(appPassword))
        {
            await _secretStore.SetAsync(SecretNames.SmtpPassword, appPassword, cancellationToken).ConfigureAwait(false);
        }

        await _auditLog.WriteAsync(
            new AuditEvent(AuditEventType.SmtpSettingsChanged, session.UserId, session.UserName, Detail: $"servidor={normalized.Host}:{normalized.Port}"),
            cancellationToken).ConfigureAwait(false);
        LogSaved(normalized.Host, normalized.Port);
    }

    /// <summary>Valida la configuración y devuelve errores en español.</summary>
    /// <param name="settings">Configuración.</param>
    /// <returns>Errores (vacío si es válida).</returns>
    public static IReadOnlyList<string> Validate(SmtpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var errors = new List<string>();
        string host = settings.Host?.Trim() ?? string.Empty;
        if (host.Length is 0 or > MaxHostLength || host.Contains(' ', StringComparison.Ordinal) || Uri.CheckHostName(host) == UriHostNameType.Unknown)
        {
            errors.Add("Escribe el servidor SMTP, por ejemplo smtp.gmail.com.");
        }

        if (settings.Port is < 1 or > MaxPort)
        {
            errors.Add("El puerto debe estar entre 1 y 65535 (normalmente 587 o 465).");
        }

        if (string.IsNullOrWhiteSpace(settings.UserName))
        {
            errors.Add("Escribe el usuario de la cuenta de correo.");
        }

        if (!AccountRequestValidator.IsValidEmail(settings.FromAddress))
        {
            errors.Add("Escribe un correo de remitente válido.");
        }

        return errors;
    }

    private async Task ReportTamperingAsync(CancellationToken cancellationToken)
    {
        LogTamperedFile();

        // Se audita una vez por ejecución para no llenar el registro en cada lectura.
        if (Interlocked.Exchange(ref _tamperAudited, 1) == 0)
        {
            await _auditLog.WriteAsync(new AuditEvent(AuditEventType.IntegrityCheckFailed, Detail: "objeto=smtp.json"), cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "smtp.json fue modificado fuera de la aplicación o está dañado; se ignora.")]
    private partial void LogTamperedFile();

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer smtp.json (bloqueado por otro proceso o sin permisos).")]
    private partial void LogUnreadableFile();

    [LoggerMessage(Level = LogLevel.Information, Message = "Configuración SMTP guardada ({Host}:{Port}).")]
    private partial void LogSaved(string host, int port);
}
