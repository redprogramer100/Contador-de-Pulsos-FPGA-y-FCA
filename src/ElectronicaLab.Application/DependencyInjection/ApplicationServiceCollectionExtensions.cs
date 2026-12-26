using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Application.Startup;
using ElectronicaLab.Application.Startup.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ElectronicaLab.Application.DependencyInjection;

/// <summary>Registro de los casos de uso de Application. Las opciones se enlazan en el composition root.</summary>
public static class ApplicationServiceCollectionExtensions
{
    /// <summary>Registra servicios de Application como singletons (aplicación de un solo usuario).</summary>
    /// <param name="services">Colección de servicios.</param>
    /// <returns>La misma colección.</returns>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton<IPasswordPolicy, PasswordPolicy>();
        services.AddSingleton<AccountRequestValidator>();
        services.AddSingleton<RecoveryCodeIssuer>();
        services.AddSingleton<SecurityEmailNotifier>();
        services.AddSingleton<UnknownUserLockoutTracker>();
        services.AddSingleton<ResetAttemptLimiter>();

        services.AddSingleton<ISessionService, SessionService>();
        services.AddSingleton<IAuthenticationService, AuthenticationService>();
        services.AddSingleton<IFirstRunSetupService, FirstRunSetupService>();
        services.AddSingleton<IAccountService, AccountService>();
        services.AddSingleton<IUserAdministrationService, UserAdministrationService>();
        services.AddSingleton<IPasswordResetService, PasswordResetService>();
        services.AddSingleton<ICalibrationService, CalibrationService>();

        // Asistente de calibración por pasos (ADR 0009 y 0012): cada fila la mide el orquestador con uno o dos
        // IPulseCounter (los adaptadores Fca3100PulseCounter y FpgaPulseCounter los registra Infrastructure junto a su
        // cliente) y la calcula el motor.
        services.AddSingleton<IMultiCounterRowAcquirer, MultiCounterRowAcquirer>();
        services.AddSingleton<IInstrumentSettingsAudit, InstrumentSettingsAudit>();

        // Aviso de límite del filtro de ruido del FPGA: lo comparten el panel del contador y la página de adquisición.
        services.AddSingleton<FpgaFilterLimitMonitor>();

        // Último resultado de «Probar filtro» de la sesión: se vuelve a mostrar al reabrir el panel del FPGA.
        services.AddSingleton<FpgaFilterTestHistory>();
        services.AddSingleton<ICalibrationCalculator, CalibrationCalculator>();
        services.AddSingleton<ICalibrationPointAudit, CalibrationPointAudit>();

        // Configuración de patrones: biblioteca de instrumentos validada, auditada y con aviso de cambios.
        services.AddSingleton<IInstrumentLibraryService, InstrumentLibraryService>();

        // Firma electrónica (contraseña del usuario de la sesión) para guardar o restaurar la biblioteca. El registro de
        // firmas es único para que cada firma emitida se consuma una sola vez en la operación firmada (QA2-013).
        services.AddSingleton<ElectronicSignatureLedger>();
        services.AddSingleton<IElectronicSignatureService, ElectronicSignatureService>();

        services.AddSingleton<IStartupLoader, StartupLoader>();
        services.AddSingleton<IStartupTask, VerifyDatabaseIntegrityStartupTask>();
        services.AddSingleton<IStartupTask, VerifyAuditChainStartupTask>();
        services.AddSingleton<IStartupTask, LoadMeasurementSettingsStartupTask>();
        services.AddSingleton<IStartupTask, CheckEmailConfigurationStartupTask>();
        return services;
    }
}
