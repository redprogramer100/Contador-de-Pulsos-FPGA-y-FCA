using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.InstrumentLibrary;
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

        // Asistente de calibración por pasos: adquisición de filas con el FCA3100 y motor de cálculo (ADR 0009).
        services.AddSingleton<IRowAcquirer, Fca3100RowAcquirer>();

        // Dos contadores (ADR 0012): orquestador de una fila con uno o varios IPulseCounter. Los adaptadores
        // (Fca3100PulseCounter, FpgaPulseCounter) los registra Infrastructure junto a su cliente.
        services.AddSingleton<IMultiCounterRowAcquirer, MultiCounterRowAcquirer>();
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
