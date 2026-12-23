using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Auditing;
using ElectronicaLab.Infrastructure.Email;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Visa;
using ElectronicaLab.Infrastructure.Measurement;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ElectronicaLab.Infrastructure.DependencyInjection;

/// <summary>Registro de adaptadores de Infrastructure.</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>Registra persistencia, seguridad, correo, auditoría, la serie de calibración y el contador FCA3100.</summary>
    /// <param name="services">Colección de servicios.</param>
    /// <param name="configuration">Configuración de la app.</param>
    /// <returns>La misma colección.</returns>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.TryAddSingleton(TimeProvider.System);

        services.AddOptions<StorageOptions>().Bind(configuration.GetSection(StorageOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<StoragePaths>();

        services.AddDbContextFactory<ElectronicaLabDbContext>((provider, options) =>
            options.UseSqlite(provider.GetRequiredService<StoragePaths>().ConnectionString));
        services.AddSingleton<IntegrityKeyProvider>();
        services.AddSingleton<IIdentityUnitOfWorkFactory, IdentityUnitOfWorkFactory>();
        services.AddSingleton<IDatabaseInitializer, DatabaseInitializer>();

        services.AddSingleton<ISecretStore, DpapiSecretStore>();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<HmacCodeHasher>();
        services.AddSingleton<ICodeHasher>(provider => provider.GetRequiredService<HmacCodeHasher>());
        services.AddSingleton<ISecretCodeGenerator, SecretCodeGenerator>();
        services.AddSingleton<IAuditLog, HmacAuditLog>();

        services.AddSingleton<SmtpSettingsStore>();
        services.AddSingleton<ISmtpSettingsStore>(provider => provider.GetRequiredService<SmtpSettingsStore>());
        services.AddSingleton<IEmailTemplateRenderer, EmbeddedEmailTemplateRenderer>();
        services.AddSingleton<CalibrationFileStore>();
        services.AddSingleton<ICalibrationStore>(provider => provider.GetRequiredService<CalibrationFileStore>());
        services.AddSingleton<IInstallationIntegrityChecker, InstallationIntegrityChecker>();
        services.AddSingleton<SmtpEmailSender>();
#if DEBUG
        // Solo en Debug: los correos se guardan como .eml en la carpeta dev-mail (ADR 0003).
        services.AddSingleton<IEmailSender, DevelopmentFileEmailSender>();
#else
        services.AddSingleton<IEmailSender>(provider => provider.GetRequiredService<SmtpEmailSender>());
#endif

        // Serie de calibración: borrador autoguardado, biblioteca de instrumentos y exportación a Excel/CSV.
        services.AddSingleton<ISeriesDraftStore, SeriesDraftFileStore>();
        services.AddSingleton<IInstrumentLibraryStore, InstrumentLibraryFileStore>();
        services.AddSingleton<ICalibrationExporter, CalibrationFileExporter>();

        AddFca3100(services, configuration);
        return services;
    }

    private static void AddFca3100(IServiceCollection services, IConfiguration configuration)
    {
        // Contador FCA3100 por VISA (ADR 0008). El gestor VISA se abre al primer uso: la app arranca sin VISA instalado.
        services.AddOptions<Fca3100Options>().Bind(configuration.GetSection(Fca3100Options.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        bool simulate = configuration.GetValue<bool>($"{Fca3100Options.SectionName}:{nameof(Fca3100Options.Simulate)}");
        if (simulate)
        {
            services.AddSingleton<IScpiTransportFactory, SimulatedFca3100TransportFactory>();
        }
        else
        {
            services.AddSingleton<IScpiTransportFactory, VisaScpiTransportFactory>();
        }

        services.AddSingleton<IFca3100Client, Fca3100Client>();
        services.AddSingleton<IFca3100SettingsStore, Fca3100SettingsFileStore>();
    }
}
