using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Email;
using ElectronicaLab.Infrastructure.Measurement;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>
/// Verificación de integridad previa al Login (ADR 0007, QA-001). Detecta datos modificados fuera de la app:
/// columnas de seguridad de usuarios (MAC), instalación sin administrador activo o sin usuarios pese a tener claves, y
/// archivos <c>smtp.json</c>/<c>calibration.json</c> con MAC inválido. Cada problema se audita.
/// </summary>
public sealed partial class InstallationIntegrityChecker : IInstallationIntegrityChecker
{
    private readonly IDbContextFactory<ElectronicaLabDbContext> _contextFactory;
    private readonly IntegrityKeyProvider _integrity;
    private readonly ISecretStore _secretStore;
    private readonly SmtpSettingsStore _smtpSettings;
    private readonly CalibrationFileStore _calibration;
    private readonly IAuditLog _auditLog;
    private readonly ILogger<InstallationIntegrityChecker> _logger;

    /// <summary>Crea el verificador.</summary>
    /// <param name="contextFactory">Contextos EF.</param>
    /// <param name="integrity">MAC de integridad.</param>
    /// <param name="secretStore">Claves de la instalación.</param>
    /// <param name="smtpSettings">Configuración SMTP.</param>
    /// <param name="calibration">Factores K guardados.</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="logger">Log técnico.</param>
    public InstallationIntegrityChecker(
        IDbContextFactory<ElectronicaLabDbContext> contextFactory,
        IntegrityKeyProvider integrity,
        ISecretStore secretStore,
        SmtpSettingsStore smtpSettings,
        CalibrationFileStore calibration,
        IAuditLog auditLog,
        ILogger<InstallationIntegrityChecker> logger)
    {
        _contextFactory = contextFactory;
        _integrity = integrity;
        _secretStore = secretStore;
        _smtpSettings = smtpSettings;
        _calibration = calibration;
        _auditLog = auditLog;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<InstallationIntegrityResult> CheckAsync(CancellationToken cancellationToken = default)
    {
        var problems = new List<(string Message, string AuditDetail)>();
        await CheckUsersAsync(problems, cancellationToken).ConfigureAwait(false);

        if (await _smtpSettings.GetIntegrityStateAsync(cancellationToken).ConfigureAwait(false) == ProtectedFileState.Tampered)
        {
            problems.Add(("La configuración del correo (smtp.json) se modificó fuera de la aplicación.", "objeto=smtp.json"));
        }

        if (await _calibration.GetIntegrityStateAsync(cancellationToken).ConfigureAwait(false) == ProtectedFileState.Tampered)
        {
            problems.Add(("Los factores K guardados (calibration.json) se modificaron fuera de la aplicación.", "objeto=calibration.json"));
        }

        foreach ((string message, string detail) in problems)
        {
            LogProblem(detail);
            await _auditLog.WriteAsync(new AuditEvent(AuditEventType.IntegrityCheckFailed, Detail: detail), cancellationToken).ConfigureAwait(false);
        }

        return problems.Count == 0
            ? InstallationIntegrityResult.Intact
            : new InstallationIntegrityResult(false, problems.Select(problem => problem.Message).ToList());
    }

    private async Task CheckUsersAsync(List<(string Message, string AuditDetail)> problems, CancellationToken cancellationToken)
    {
        await using ElectronicaLabDbContext context = await _contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        List<User> users = await context.Users.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (users.Count == 0)
        {
            if (await _secretStore.GetAsync(SecretNames.CodeHmacKey, cancellationToken).ConfigureAwait(false) is not null)
            {
                problems.Add(("La instalación ya estaba configurada, pero la lista de usuarios está vacía.", "objeto=usuarios; motivo=vacia"));
            }

            return;
        }

        int tampered = 0;
        foreach (User user in users)
        {
            if (!await _integrity.VerifyAsync(UserIntegrity.Purpose, UserIntegrity.Fields(user), user.IntegrityMac, cancellationToken).ConfigureAwait(false))
            {
                tampered++;
            }
        }

        if (tampered > 0)
        {
            problems.Add(($"Los datos de {tampered} usuario(s) se modificaron fuera de la aplicación (rol, estado o contraseña).", $"objeto=usuarios; alterados={tampered}"));
        }

        if (!users.Exists(user => user.IsActive && user.Role == UserRole.Administrator))
        {
            problems.Add(("No queda ningún administrador activo.", "objeto=usuarios; motivo=sin-administrador"));
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Verificación de integridad de la instalación: {Problem}.")]
    private partial void LogProblem(string problem);
}
