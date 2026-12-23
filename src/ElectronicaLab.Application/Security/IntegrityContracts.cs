namespace ElectronicaLab.Application.Security;

/// <summary>Resultado de la verificación de integridad de la instalación al arrancar.</summary>
/// <param name="IsIntact"><c>true</c> si no se detectó ninguna modificación externa.</param>
/// <param name="Problems">Descripción breve, para el usuario, de cada problema detectado (sin datos sensibles).</param>
public sealed record InstallationIntegrityResult(bool IsIntact, IReadOnlyList<string> Problems)
{
    /// <summary>Instalación íntegra.</summary>
    public static InstallationIntegrityResult Intact { get; } = new(true, []);
}

/// <summary>
/// Comprueba, antes del Login, que los datos locales no se modificaron fuera de la app (ADR 0007, QA-001):
/// HMAC de las columnas de seguridad de cada usuario, de <c>smtp.json</c> y de <c>calibration.json</c>, que exista un
/// administrador activo y que no falten usuarios en una instalación ya configurada. Si falla, la app no continúa.
/// </summary>
public interface IInstallationIntegrityChecker
{
    /// <summary>Ejecuta la verificación y audita cada problema como <c>IntegrityCheckFailed</c>.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<InstallationIntegrityResult> CheckAsync(CancellationToken cancellationToken = default);
}
