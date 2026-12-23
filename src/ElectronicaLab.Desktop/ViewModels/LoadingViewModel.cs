using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Startup;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Pantalla de carga posterior al Login: ejecuta las tareas reales de arranque y muestra su progreso.</summary>
public sealed partial class LoadingViewModel : ObservableObject
{
    private readonly IStartupLoader _startupLoader;
    private readonly IWindowService _windowService;
    private readonly IDialogService _dialogService;
    private readonly IAuthenticationService _authenticationService;
    private readonly StartupWarningsStore _warningsStore;
    private readonly ILogger<LoadingViewModel> _logger;

    /// <summary>Progreso 0–100.</summary>
    [ObservableProperty]
    private double _progressPercent;

    /// <summary>Tarea en curso.</summary>
    [ObservableProperty]
    private string _statusMessage = "Iniciando…";

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="startupLoader">Cargador de arranque.</param>
    /// <param name="windowService">Navegación.</param>
    /// <param name="dialogService">Mensajes.</param>
    /// <param name="authenticationService">Para cerrar sesión si la carga falla.</param>
    /// <param name="warningsStore">Avisos para el panel.</param>
    /// <param name="appInfo">Copyright y versión.</param>
    /// <param name="logger">Log técnico.</param>
    public LoadingViewModel(
        IStartupLoader startupLoader,
        IWindowService windowService,
        IDialogService dialogService,
        IAuthenticationService authenticationService,
        StartupWarningsStore warningsStore,
        IAppInfo appInfo,
        ILogger<LoadingViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(appInfo);
        _startupLoader = startupLoader;
        _windowService = windowService;
        _dialogService = dialogService;
        _authenticationService = authenticationService;
        _warningsStore = warningsStore;
        _logger = logger;
        CopyrightText = appInfo.CopyrightText;
        VersionText = appInfo.VersionText;
    }

    /// <summary>Aviso de copyright.</summary>
    public string CopyrightText { get; }

    /// <summary>Versión de la app.</summary>
    public string VersionText { get; }

    /// <summary>Ejecuta la carga (la vista lo invoca en <c>Loaded</c>).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand]
    private async Task StartAsync(CancellationToken cancellationToken)
    {
        // Progress<T> captura el contexto de UI: los avisos llegan al hilo de la vista.
        var progress = new Progress<LoadingProgress>(report =>
        {
            ProgressPercent = report.Percent;
            StatusMessage = report.Message;
        });

        StartupResult result;
        try
        {
            result = await _startupLoader.LoadAsync(progress, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            LogLoadFailed(ex);
            result = new StartupResult(false, "Preparación del panel", []);
        }

        if (result.Succeeded)
        {
            _warningsStore.Warnings = result.Warnings;
            _windowService.ShowMeasurementPanel();
            return;
        }

        _dialogService.ShowMessage(
            "No se pudo preparar el panel",
            $"Falló el paso: «{result.FailedStep}».\nVuelve a iniciar sesión. Si el problema continúa, avisa al administrador (el detalle técnico quedó en el registro).",
            DialogKind.Error);
        await _authenticationService.LogoutAsync(SessionEndReason.UserLogout, CancellationToken.None);
        _windowService.ShowLogin();
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "La carga de arranque falló de forma inesperada.")]
    private partial void LogLoadFailed(Exception exception);
}
