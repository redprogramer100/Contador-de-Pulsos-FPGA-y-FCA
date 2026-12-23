using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Startup;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Desktop.ViewModels.Instruments;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ElectronicaLab.Desktop;

/// <summary>Registro de la capa de escritorio y enlace de las opciones de Application.</summary>
public static class DesktopServiceCollectionExtensions
{
    /// <summary>Enlaza y valida al arrancar las opciones de Application (secciones de appsettings.json).</summary>
    /// <param name="services">Colección de servicios.</param>
    /// <param name="configuration">Configuración.</param>
    /// <returns>La misma colección.</returns>
    public static IServiceCollection AddApplicationOptions(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddOptions<StartupOptions>().Bind(configuration.GetSection(StartupOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<SecurityOptions>().Bind(configuration.GetSection(SecurityOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();

        // Mínimos de seguridad fijados en el código, se configure lo que se configure (QA-006).
        services.PostConfigure<SecurityOptions>(SecurityBaseline.Enforce);
        services.AddOptions<PasswordResetOptions>().Bind(configuration.GetSection(PasswordResetOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddOptions<MeasurementOptions>().Bind(configuration.GetSection(MeasurementOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        return services;
    }

    /// <summary>Registra servicios de UI y ViewModels (transitorios).</summary>
    /// <param name="services">Colección de servicios.</param>
    /// <returns>La misma colección.</returns>
    public static IServiceCollection AddDesktop(this IServiceCollection services)
    {
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IWindowService, WindowService>();
        services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        services.AddSingleton<IUiTimerFactory, DispatcherUiTimerFactory>();
        services.AddSingleton<IClipboardService, WpfClipboardService>();
        services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        services.AddSingleton<IPrintService, WpfPrintService>();
        services.AddSingleton<IAppInfo, AssemblyAppInfo>();
        services.AddSingleton<StartupWarningsStore>();
        services.AddSingleton<IExportHeaderSource>(provider => new ExportHeaderSource(
            provider.GetRequiredService<ISessionService>(),
            provider.GetRequiredService<IFca3100Client>(),
            provider.GetRequiredService<IFpgaCounterClient>(),
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<SessionCoordinator>();
        services.AddSingleton<UserActivityMonitor>();

        services.AddTransient<FirstRunSetupViewModel>();
        services.AddTransient<LoginViewModel>();
        services.AddTransient<LoadingViewModel>();
        services.AddTransient<MeasurementPanelViewModel>();
        services.AddTransient<CalibrationWizardViewModel>();
        services.AddTransient<AcquisitionPageViewModel>();
        services.AddTransient<PasswordResetViewModel>();
        services.AddTransient<ChangePasswordViewModel>();
        services.AddTransient<RecoveryCodesViewModel>();
        services.AddTransient<SmtpSettingsViewModel>();
        services.AddTransient<Fca3100ConnectionViewModel>();
        services.AddTransient<FpgaConnectionViewModel>();
        services.AddTransient<InstrumentLibraryViewModel>();
        services.AddTransient<RestoreLibraryBackupViewModel>();
        services.AddTransient<SignatureViewModel>();
        return services;
    }
}
