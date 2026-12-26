using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Auditing;
using ElectronicaLab.Infrastructure.Email;
using ElectronicaLab.Infrastructure.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Serial;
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
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Infrastructure.DependencyInjection;

/// <summary>Registro de adaptadores de Infrastructure.</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>Registra persistencia, seguridad, correo, auditoría, la serie de calibración y los contadores FCA3100 y FPGA.</summary>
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
        AddFpga(services, configuration);
        return services;
    }

    private static void AddFca3100(IServiceCollection services, IConfiguration configuration)
    {
        // Contador FCA3100 por VISA (ADR 0008). El gestor VISA se abre al primer uso: la app arranca sin VISA instalado.
        services.AddOptions<Fca3100Options>().Bind(configuration.GetSection(Fca3100Options.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        bool simulate = configuration.GetValue<bool>($"{Fca3100Options.SectionName}:{nameof(Fca3100Options.Simulate)}");
        if (simulate)
        {
            // Señal común con el simulador del FPGA: con «Ambos» los dos equipos simulados ven las mismas frecuencias.
            services.TryAddSingleton<SimulatedFlowSignal>();
            services.AddSingleton<IScpiTransportFactory>(provider => new SimulatedFca3100TransportFactory(
                provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<SimulatedFlowSignal>()));
        }
        else
        {
            services.AddSingleton<IScpiTransportFactory, VisaScpiTransportFactory>();
        }

        // Un único cliente para las dos interfaces: IFca3100GateControl (apertura en dos fases, ADR 0012) es el mismo objeto.
        services.AddSingleton<Fca3100Client>();
        services.AddSingleton<IFca3100Client>(provider => provider.GetRequiredService<Fca3100Client>());
        services.AddSingleton<IFca3100GateControl>(provider => provider.GetRequiredService<Fca3100Client>());
        services.AddSingleton<IFca3100SettingsStore, Fca3100SettingsFileStore>();
        services.AddSingleton<IPulseCounter>(provider => new Fca3100PulseCounter(
            provider.GetRequiredService<IFca3100Client>(),
            provider.GetRequiredService<IFca3100GateControl>(),
            provider.GetRequiredService<TimeProvider>()));
    }

    private static void AddFpga(IServiceCollection services, IConfiguration configuration)
    {
        // Contador FPGA por puerto serie (ADR 0012). El puerto se abre solo al pulsar Conectar; COM11 nunca (ForbiddenSerialPorts).
        services.AddOptions<FpgaOptions>().Bind(configuration.GetSection(FpgaOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        bool simulate = configuration.GetValue<bool>($"{FpgaOptions.SectionName}:{nameof(FpgaOptions.Simulate)}");
        if (simulate)
        {
            services.TryAddSingleton<SimulatedFlowSignal>();
            services.AddSingleton<ISerialLineTransportFactory>(provider => new SimulatedFpgaTransportFactory(
                provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<SimulatedFlowSignal>())
            {
                // Como la placa real (50–70 ms por respuesta), para ver en la UI tiempos parecidos.
                ResponseLatency = TimeSpan.FromMilliseconds(50),
            });
        }
        else
        {
            services.AddSingleton<ISerialLineTransportFactory, SerialPortLineTransportFactory>();
        }

        services.AddSingleton<IFpgaCounterClient, FpgaCounterClient>();
        services.AddSingleton<IFpgaCounterSettingsStore, FpgaCounterSettingsFileStore>();
        services.AddSingleton<IPulseCounter>(provider => new FpgaPulseCounter(
            provider.GetRequiredService<IFpgaCounterClient>(),
            provider.GetRequiredService<TimeProvider>(),
            TimeSpan.FromMilliseconds(provider.GetRequiredService<IOptions<FpgaOptions>>().Value.GateEndMarginMilliseconds),
            provider.GetService<FpgaFilterLimitMonitor>()));
    }
}
