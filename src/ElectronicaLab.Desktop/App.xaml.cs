using System.Globalization;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.DependencyInjection;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Infrastructure.DependencyInjection;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace ElectronicaLab.Desktop;

/// <summary>
/// Composition root: Generic Host, Serilog, DI, opciones validadas, inicialización de BD y navegación inicial
/// (asistente de primer arranque o Login). Ver docs/arquitectura.md.
/// </summary>
/// <remarks>
/// IMPORTANTE: usar siempre <c>System.Windows.Application</c> con nombre completo. Dentro del namespace
/// <c>ElectronicaLab.*</c> el nombre corto <c>Application</c> se resuelve como el namespace <c>ElectronicaLab.Application</c>
/// (error CS0118).
/// </remarks>
public partial class App : System.Windows.Application
{
    /// <summary>Cultura de presentación (coma decimal), ver docs/arquitectura.md.</summary>
    public const string DisplayCultureName = "es-BO";

    private const string ProductTitle = "Electrónica Lab";
    private const string LogFileName = "electronicalab-.log";
    private const int RetainedLogFiles = 30;
    private const string LogOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan EmailFlushTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Código de salida cuando la verificación de integridad bloquea la app.</summary>
    public const int ExitCodeIntegrityFailure = 2;

    private IHost? _host;

    /// <inheritdoc />
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ConfigureCulture();
        RegisterGlobalExceptionHandlers();
#if DEBUG
        Diagnostics.BindingErrorTraceListener.Register();
        Diagnostics.DebugWindowCapture.StartIfRequested();
#endif

        try
        {
            _host = BuildHost(e.Args);
            await _host.StartAsync();
            Log.Information("Electrónica Lab iniciado (entorno {Environment}).", _host.Services.GetRequiredService<IHostEnvironment>().EnvironmentName);

            IServiceProvider services = _host.Services;
            await services.GetRequiredService<IDatabaseInitializer>().InitializeAsync();
            services.GetRequiredService<SessionCoordinator>().Start();
            services.GetRequiredService<UserActivityMonitor>().Start();

            bool setupRequired = await services.GetRequiredService<IFirstRunSetupService>().IsSetupRequiredAsync();
            IWindowService windows = services.GetRequiredService<IWindowService>();
            if (!setupRequired && !await VerifyInstallationAsync(services))
            {
                Shutdown(ExitCodeIntegrityFailure);
                return;
            }

            if (setupRequired)
            {
                windows.ShowFirstRunSetup();
            }
            else
            {
                windows.ShowLogin();
            }
        }
        catch (Exception ex)
        {
            // Aquí puede que la DI no exista todavía: se usa MessageBox (solo en el composition root, nunca en ViewModels).
            Log.Fatal(ex, "No se pudo iniciar la aplicación.");
            MessageBox.Show(
                "No se pudo iniciar Electrónica Lab. Cierra otras copias abiertas e inténtalo de nuevo. Si continúa, avisa a soporte (el detalle quedó en el registro técnico).",
                ProductTitle,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    /// <inheritdoc />
    protected override void OnExit(ExitEventArgs e)
    {
        IHost? host = _host;
        _host = null;
        if (host is not null)
        {
            // Lo que está atado al hilo de UI se libera aquí, antes de pasar al pool.
            host.Services.GetRequiredService<UserActivityMonitor>().Dispose();
            host.Services.GetRequiredService<SessionCoordinator>().Dispose();

            // Se ejecuta en el pool para no bloquear esperando continuaciones del hilo de UI.
            try
            {
                bool finished = Task.Run(() => ShutdownAsync(host)).Wait(ShutdownTimeout);
                if (!finished)
                {
                    Log.Warning("El cierre ordenado superó {Timeout}.", ShutdownTimeout);
                }
            }
            catch (AggregateException ex)
            {
                // Al salir no se molesta al usuario: solo queda constancia en el log.
                Log.Error(ex, "Error al liberar los servicios durante el cierre.");
            }
        }

        Log.Information("Electrónica Lab cerrado.");
        Log.CloseAndFlush();
        base.OnExit(e);
    }

    /// <summary>
    /// Verifica que los datos locales no se modificaron fuera de la app (ADR 0007). Si fallan, explica qué pasó y cómo
    /// recuperarse, y la app no continúa: así un cambio de rol o de servidor SMTP hecho a mano no se aprovecha.
    /// </summary>
    private static async Task<bool> VerifyInstallationAsync(IServiceProvider services)
    {
        InstallationIntegrityResult integrity = await services.GetRequiredService<IInstallationIntegrityChecker>().CheckAsync();
        if (integrity.IsIntact)
        {
            // Instalación configurada y sana: se precarga la clave de códigos para no esperar a DPAPI en el hilo de UI (QA-022).
            await services.GetRequiredService<HmacCodeHasher>().PreloadKeyAsync();
            return true;
        }

        string dataDirectory = services.GetRequiredService<StoragePaths>().DataDirectory;
        services.GetRequiredService<IDialogService>().ShowMessage(
            "Datos modificados fuera de la aplicación",
            "Por seguridad, Electrónica Lab no se abrirá porque se detectaron cambios hechos fuera de la aplicación:\n\n• "
                + string.Join("\n• ", integrity.Problems)
                + "\n\nAvisa al administrador. Para recuperar el equipo, restaura una copia de seguridad de la carpeta de datos "
                + $"o, si no la hay, borra la carpeta «{dataDirectory}» y vuelve a configurar la aplicación (se perderán los usuarios y la configuración).",
            DialogKind.Error);
        return false;
    }

    private static IHost BuildHost(string[] args)
    {
        // Sin los proveedores por defecto: en Release ni los argumentos ni las variables de entorno pueden cambiar la
        // configuración (p. ej. desactivar el cierre por inactividad o apuntar a otra carpeta de datos; QA-006).
        var settings = new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = AppContext.BaseDirectory,
#if DEBUG
            EnvironmentName = Environments.Development,
#else
            EnvironmentName = Environments.Production,
#endif
        };
        HostApplicationBuilder builder = Host.CreateApplicationBuilder(settings);
        builder.Configuration
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false, reloadOnChange: false)
            .AddJsonFile($"appsettings.{builder.Environment.EnvironmentName}.json", optional: true, reloadOnChange: false);
#if DEBUG
        // Solo desarrollo y pruebas: permite, por ejemplo, Storage__DataDirectory=%TEMP%\... para no tocar los datos reales.
        builder.Configuration.AddEnvironmentVariables().AddCommandLine(args);
#endif

        // La carpeta de datos se crea con ACL privada ANTES de que Serilog cree la de logs (si no, heredaría permisos).
        var storagePaths = new StoragePaths(Microsoft.Extensions.Options.Options.Create(
            builder.Configuration.GetSection(StorageOptions.SectionName).Get<StorageOptions>() ?? new StorageOptions()));
        storagePaths.EnsureDataDirectory();
        string dataDirectory = storagePaths.DataDirectory;
        Log.Logger = new LoggerConfiguration()
            .ReadFrom.Configuration(builder.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.File(
                System.IO.Path.Combine(dataDirectory, "logs", LogFileName),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: RetainedLogFiles,
                outputTemplate: LogOutputTemplate,
                formatProvider: CultureInfo.InvariantCulture)
            .CreateLogger();
        builder.Services.AddSerilog(Log.Logger, dispose: false);
        if (!storagePaths.IsDefaultLocation)
        {
            Log.Warning("Se usa una carpeta de datos no predeterminada: {DataDirectory}.", dataDirectory);
        }

        builder.Services
            .AddApplicationOptions(builder.Configuration)
            .AddApplication()
            .AddInfrastructure(builder.Configuration)
            .AddDesktop();
        return builder.Build();
    }

    private static async Task ShutdownAsync(IHost host)
    {
        IServiceProvider services = host.Services;
        try
        {
            // Nunca dejar la sesión VISA del FCA3100 abierta (se audita la desconexión antes de cerrar sesión).
            await services.GetRequiredService<IFca3100Client>().DisconnectAsync().WaitAsync(ShutdownTimeout).ConfigureAwait(false);

            // Igual con el contador FPGA: se cancela una compuerta en curso (CLR) y se cierra el puerto serie.
            await services.GetRequiredService<IFpgaCounterClient>().DisconnectAsync().WaitAsync(ShutdownTimeout).ConfigureAwait(false);

            if (services.GetRequiredService<ISessionService>().IsAuthenticated)
            {
                await services.GetRequiredService<IAuthenticationService>().LogoutAsync(SessionEndReason.ApplicationExit).ConfigureAwait(false);
            }

            await services.GetRequiredService<SecurityEmailNotifier>().WhenAllDeliveredAsync().WaitAsync(EmailFlushTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Error durante el cierre ordenado.");
        }

        await host.StopAsync(ShutdownTimeout).ConfigureAwait(false);
        if (host is IAsyncDisposable asyncDisposable)
        {
            // Hay singletons que pueden implementar solo IAsyncDisposable: se liberan por la vía asíncrona.
            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            host.Dispose();
        }
    }

    private static void ConfigureCulture()
    {
        var culture = CultureInfo.GetCultureInfo(DisplayCultureName);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        Thread.CurrentThread.CurrentCulture = culture;
        Thread.CurrentThread.CurrentUICulture = culture;

        // Sin esto los StringFormat de XAML usan en-US aunque la cultura del hilo sea es-BO.
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement),
            new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(culture.IetfLanguageTag)));
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Excepción no controlada (terminando: {IsTerminating}).", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Excepción no observada en una tarea.");
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Código corto para que el usuario lo dicte a soporte y se encuentre en el log.
        string errorCode = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        Log.Error(e.Exception, "Error no controlado en la interfaz. Código {ErrorCode}.", errorCode);
        e.Handled = true;
        MessageBox.Show(
            $"Ocurrió un problema inesperado. Si se repite, avisa a soporte e indica el código {errorCode}.",
            ProductTitle,
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
    }
}
