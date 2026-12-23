using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Ventana principal: barra lateral (usuario, correo, contraseña, conexión FCA3100, configuración de patrones, cerrar
/// sesión) y, en el centro, el asistente de calibración por pasos (<see cref="CalibrationWizardViewModel"/>).
/// </summary>
public sealed partial class MeasurementPanelViewModel : ObservableObject, IDisposable
{
    private readonly IAuthenticationService _authenticationService;
    private readonly IWindowService _windowService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<MeasurementPanelViewModel> _logger;
    private bool _disposed;

    /// <summary>Avisos de la carga (o <c>null</c>).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasWarning))]
    private string? _warningText;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="sessionService">Sesión del usuario.</param>
    /// <param name="authenticationService">Cierre de sesión.</param>
    /// <param name="windowService">Navegación y diálogos.</param>
    /// <param name="dialogService">Mensajes.</param>
    /// <param name="warningsStore">Avisos de la carga.</param>
    /// <param name="appInfo">Copyright.</param>
    /// <param name="wizard">Asistente de calibración.</param>
    /// <param name="logger">Log técnico.</param>
    public MeasurementPanelViewModel(
        ISessionService sessionService,
        IAuthenticationService authenticationService,
        IWindowService windowService,
        IDialogService dialogService,
        StartupWarningsStore warningsStore,
        IAppInfo appInfo,
        CalibrationWizardViewModel wizard,
        ILogger<MeasurementPanelViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(sessionService);
        ArgumentNullException.ThrowIfNull(warningsStore);
        ArgumentNullException.ThrowIfNull(appInfo);
        _authenticationService = authenticationService;
        _windowService = windowService;
        _dialogService = dialogService;
        _logger = logger;
        Wizard = wizard;
        Wizard.PropertyChanged += OnWizardPropertyChanged;

        UserSession? user = sessionService.Current;
        CurrentUserName = user?.UserName ?? string.Empty;
        IsAdministrator = user?.Role == UserRole.Administrator;
        CurrentRoleText = IsAdministrator ? "Administrador" : "Operador";
        CopyrightText = appInfo.CopyrightText;
        WarningText = warningsStore.Warnings.Count == 0
            ? null
            : "Avisos de la carga: " + string.Join(" ", warningsStore.Warnings.Select(warning => warning.TrimEnd('…', '.') + "."));
    }

    /// <summary>Asistente de calibración (contenido central).</summary>
    public CalibrationWizardViewModel Wizard { get; }

    /// <summary>Usuario de la sesión.</summary>
    public string CurrentUserName { get; }

    /// <summary>Rol en texto ("Administrador" / "Operador").</summary>
    public string CurrentRoleText { get; }

    /// <summary><c>true</c> si el usuario es administrador (muestra opciones de configuración).</summary>
    public bool IsAdministrator { get; }

    /// <summary>Aviso de copyright del pie.</summary>
    public string CopyrightText { get; }

    /// <summary><c>true</c> si hay avisos de la carga.</summary>
    public bool HasWarning => !string.IsNullOrEmpty(WarningText);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Wizard.PropertyChanged -= OnWizardPropertyChanged;
        Wizard.Dispose();
    }

    [RelayCommand]
    private Task LoadAsync() => Wizard.Acquisition.LoadCommand.ExecuteAsync(null);

    [RelayCommand]
    private async Task LogoutAsync()
    {
        if (Wizard.IsMeasuring)
        {
            if (!_dialogService.Confirm(
                    "Medición en curso",
                    "Hay una medición en curso. Si cierras sesión se detendrá y se descartará la fila que se está midiendo. ¿Quieres detenerla y salir?",
                    "Detener y cerrar sesión",
                    "Seguir midiendo",
                    isDestructive: true))
            {
                return;
            }

            await Wizard.Acquisition.StopAndWaitAsync().ConfigureAwait(true);
        }

        await _authenticationService.LogoutAsync(SessionEndReason.UserLogout).ConfigureAwait(true);
        LogLoggedOut();
        _windowService.ShowLogin();
    }

    [RelayCommand]
    private void OpenSmtpSettings()
    {
        if (IsAdministrator)
        {
            _windowService.ShowSmtpSettingsDialog();
        }
    }

    /// <summary>Abre «Conexión FCA3100» (no durante una medición: QA4-002).</summary>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanOpenCounterConnections))]
    private Task OpenFca3100Connection() => Wizard.Acquisition.OpenInstrumentSettingsCommand.ExecuteAsync(null);

    /// <summary>Abre «Conexión contador FPGA» (no durante una medición: QA4-002).</summary>
    [RelayCommand(CanExecute = nameof(CanOpenCounterConnections))]
    private void OpenFpgaConnection() => Wizard.Acquisition.OpenFpgaSettingsCommand.Execute(null);

    private bool CanOpenCounterConnections() => !Wizard.IsMeasuring;

    private void OnWizardPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalibrationWizardViewModel.IsMeasuring))
        {
            OpenFca3100ConnectionCommand.NotifyCanExecuteChanged();
            OpenFpgaConnectionCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>
    /// Abre «Configuración de patrones». Al guardar allí, el asistente recarga la biblioteca y recalcula los pasos 2 y 3
    /// (aviso <c>IInstrumentLibraryService.LibraryChanged</c>); las filas medidas no cambian.
    /// </summary>
    [RelayCommand]
    private void OpenInstrumentLibrary() => _windowService.ShowInstrumentLibraryDialog();

    [RelayCommand]
    private void ChangePassword()
    {
        if (_windowService.ShowChangePasswordDialog())
        {
            _dialogService.ShowMessage("Contraseña cambiada", "Tu contraseña se cambió correctamente.");
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Cierre de sesión desde el panel.")]
    private partial void LogLoggedOut();
}
