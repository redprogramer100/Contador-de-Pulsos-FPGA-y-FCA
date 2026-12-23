using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Asistente de primer arranque: crea la cuenta del primer administrador (no hay credenciales por defecto).</summary>
public sealed partial class FirstRunSetupViewModel : ObservableObject
{
    /// <summary>Longitud a partir de la cual una contraseña válida se considera "buena".</summary>
    public const int GoodPasswordLength = 14;

    /// <summary>Longitud a partir de la cual una contraseña válida se considera "muy buena".</summary>
    public const int StrongPasswordLength = 20;

    private readonly IFirstRunSetupService _setupService;
    private readonly IPasswordPolicy _passwordPolicy;
    private readonly IWindowService _windowService;
    private readonly IDialogService _dialogService;
    private readonly ILogger<FirstRunSetupViewModel> _logger;

    /// <summary>Usuario del administrador.</summary>
    [ObservableProperty]
    private string _userName = string.Empty;

    /// <summary>Correo del administrador.</summary>
    [ObservableProperty]
    private string _email = string.Empty;

    /// <summary><c>true</c> mientras se crea la cuenta.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CreateAdministratorCommand))]
    private bool _isBusy;

    /// <summary>Indicador de fortaleza de la contraseña escrita.</summary>
    [ObservableProperty]
    private string _passwordStrengthText = string.Empty;

    /// <summary>
    /// Nivel numérico de fortaleza para la barra segmentada (QA-013):
    /// 0 = sin contraseña, 1 = no válida, 2 = aceptable, 3 = buena, 4 = muy buena.
    /// </summary>
    [ObservableProperty]
    private int _passwordStrengthLevel;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="setupService">Servicio de primer arranque.</param>
    /// <param name="passwordPolicy">Política (indicador de fortaleza).</param>
    /// <param name="windowService">Navegación.</param>
    /// <param name="dialogService">Mensajes.</param>
    /// <param name="logger">Log técnico.</param>
    public FirstRunSetupViewModel(
        IFirstRunSetupService setupService,
        IPasswordPolicy passwordPolicy,
        IWindowService windowService,
        IDialogService dialogService,
        ILogger<FirstRunSetupViewModel> logger)
    {
        _setupService = setupService;
        _passwordPolicy = passwordPolicy;
        _windowService = windowService;
        _dialogService = dialogService;
        _logger = logger;
    }

    /// <summary>Errores de validación para mostrar en lista.</summary>
    public ObservableCollection<string> ErrorMessages { get; } = [];

    /// <summary>Crea el administrador. Parámetro: [contraseña, confirmación].</summary>
    /// <param name="passwords">Campos de contraseña.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanCreate))]
    private async Task CreateAdministratorAsync(SecretInputs? passwords)
    {
        if (passwords is null)
        {
            return;
        }

        ErrorMessages.Clear();
        IsBusy = true;
        try
        {
            var request = new CreateAccountRequest(UserName, Email, passwords.RevealAt(0), passwords.RevealAt(1));
            AccountCreationResult result = await _setupService.CreateInitialAdministratorAsync(request);
            switch (result.Status)
            {
                case AccountCreationStatus.Success:
                    passwords.ClearAll();
                    _windowService.ShowRecoveryCodes(result.RecoveryCodes);
                    _dialogService.ShowMessage("Administrador creado", "Tu cuenta está lista. Inicia sesión con tu usuario y contraseña.");
                    _windowService.ShowLogin();
                    break;
                case AccountCreationStatus.SetupAlreadyCompleted:
                    _dialogService.ShowMessage("Configuración completada", "Ya existe un administrador. Inicia sesión.");
                    _windowService.ShowLogin();
                    break;
                default:
                    foreach (string error in result.Errors)
                    {
                        ErrorMessages.Add(error);
                    }

                    break;
            }
        }
        catch (Exception ex)
        {
            LogCreateFailed(ex);
            ErrorMessages.Add("No se pudo crear la cuenta por un problema inesperado. Inténtalo de nuevo.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Actualiza el indicador de fortaleza (la vista lo ejecuta al cambiar la contraseña).</summary>
    /// <param name="password">Campo de contraseña.</param>
    [RelayCommand]
    private void EvaluatePasswordStrength(ISecretInput? password)
    {
        (PasswordStrengthLevel, PasswordStrengthText) = EvaluateStrength(password?.Reveal() ?? string.Empty);
    }

    /// <summary>Describe la fortaleza de una contraseña con un texto corto.</summary>
    /// <param name="password">Contraseña.</param>
    /// <returns>Texto para el usuario (vacío si no hay contraseña).</returns>
    internal string DescribeStrength(string password) => EvaluateStrength(password).Text;

    /// <summary>Calcula el nivel (0–4) y el texto de fortaleza de una contraseña.</summary>
    /// <param name="password">Contraseña.</param>
    /// <returns>Nivel y texto.</returns>
    internal (int Level, string Text) EvaluateStrength(string password)
    {
        if (password.Length == 0)
        {
            return (0, string.Empty);
        }

        PasswordPolicyResult result = _passwordPolicy.Validate(password, UserName, Email);
        if (!result.IsValid)
        {
            return (1, "No válida: " + result.Errors[0]);
        }

        int length = new StringInfo(password).LengthInTextElements;
        return length switch
        {
            >= StrongPasswordLength => (4, "Fortaleza: muy buena"),
            >= GoodPasswordLength => (3, "Fortaleza: buena"),
            _ => (2, "Fortaleza: aceptable (más larga es más segura)"),
        };
    }

    private bool CanCreate() => !IsBusy;

    [LoggerMessage(Level = LogLevel.Error, Message = "Error al crear el primer administrador.")]
    private partial void LogCreateFailed(Exception exception);
}
