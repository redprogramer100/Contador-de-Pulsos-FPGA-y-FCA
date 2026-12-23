using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Pantalla de inicio de sesión. Muestra siempre el mismo mensaje ante credenciales incorrectas (no revela qué usuarios existen).
/// </summary>
public sealed partial class LoginViewModel : ObservableObject
{
    /// <summary>Mensaje único para usuario inexistente, contraseña incorrecta o cuenta desactivada (ADR 0002).</summary>
    public const string InvalidCredentialsMessage = "Usuario o contraseña incorrectos.";

    /// <summary>Mensaje ante un error inesperado.</summary>
    public const string UnexpectedErrorMessage = "No se pudo iniciar sesión por un problema inesperado. Inténtalo de nuevo y, si continúa, avisa al administrador.";

    private readonly IAuthenticationService _authenticationService;
    private readonly IWindowService _windowService;
    private readonly ILogger<LoginViewModel> _logger;

    /// <summary>Usuario escrito.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoginCommand))]
    private string _userName = string.Empty;

    /// <summary>Mensaje de error visible (o <c>null</c>).</summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary><c>true</c> si el último intento terminó en bloqueo temporal (la vista lo muestra en ámbar con candado).</summary>
    [ObservableProperty]
    private bool _isLockedOut;

    /// <summary><c>true</c> mientras se verifica la contraseña.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(LoginCommand))]
    private bool _isBusy;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="authenticationService">Autenticación.</param>
    /// <param name="windowService">Navegación.</param>
    /// <param name="appInfo">Copyright y versión.</param>
    /// <param name="logger">Log técnico.</param>
    public LoginViewModel(IAuthenticationService authenticationService, IWindowService windowService, IAppInfo appInfo, ILogger<LoginViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(appInfo);
        _authenticationService = authenticationService;
        _windowService = windowService;
        _logger = logger;
        CopyrightText = appInfo.CopyrightText;
        VersionText = appInfo.VersionText;
    }

    /// <summary>Aviso de copyright del pie.</summary>
    public string CopyrightText { get; }

    /// <summary>Versión de la app (p. ej. "Versión 0.1.0").</summary>
    public string VersionText { get; }

    /// <summary>Intenta iniciar sesión. Parámetro: [contraseña].</summary>
    /// <param name="passwords">Campos de contraseña de la vista.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanLogin))]
    private async Task LoginAsync(SecretInputs? passwords)
    {
        if (passwords is null || passwords.Count == 0)
        {
            return;
        }

        ErrorMessage = null;
        IsLockedOut = false;
        IsBusy = true;
        try
        {
            LoginResult result = await _authenticationService.LoginAsync(new LoginRequest(UserName, passwords.RevealAt(0)));
            passwords.ClearAll();
            await HandleResultAsync(result);
        }
        catch (Exception ex)
        {
            LogLoginError(ex);
            ErrorMessage = UnexpectedErrorMessage;
        }
        finally
        {
            passwords.ClearAll();
            IsBusy = false;
        }
    }

    /// <summary>Abre el diálogo "¿Olvidaste tu contraseña?".</summary>
    [RelayCommand]
    private void ForgotPassword() => _windowService.ShowPasswordResetDialog();

    private bool CanLogin() => !IsBusy && !string.IsNullOrWhiteSpace(UserName);

    private async Task HandleResultAsync(LoginResult result)
    {
        switch (result.Status)
        {
            case LoginStatus.Success:
                _windowService.ShowLoading();
                break;
            case LoginStatus.PasswordChangeRequired:
                if (_windowService.ShowChangePasswordDialog(isMandatory: true))
                {
                    _windowService.ShowLoading();
                }
                else
                {
                    await _authenticationService.LogoutAsync(SessionEndReason.UserLogout);
                    ErrorMessage = "Debes cambiar tu contraseña temporal para poder entrar.";
                }

                break;
            case LoginStatus.TemporarilyLocked:
                IsLockedOut = true;
                ErrorMessage = BuildLockedMessage(result.RetryAfter);
                break;
            default:
                ErrorMessage = InvalidCredentialsMessage;
                break;
        }
    }

    /// <summary>Construye el mensaje de bloqueo temporal.</summary>
    /// <param name="retryAfter">Tiempo restante.</param>
    /// <returns>Mensaje claro con los minutos a esperar.</returns>
    internal static string BuildLockedMessage(TimeSpan? retryAfter)
    {
        int minutes = Math.Max(1, (int)Math.Ceiling(retryAfter?.TotalMinutes ?? 1));
        string unit = minutes == 1 ? "minuto" : "minutos";
        return $"Demasiados intentos fallidos. Espera {minutes} {unit} y vuelve a intentarlo.";
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Error inesperado durante el inicio de sesión.")]
    private partial void LogLoginError(Exception exception);
}
