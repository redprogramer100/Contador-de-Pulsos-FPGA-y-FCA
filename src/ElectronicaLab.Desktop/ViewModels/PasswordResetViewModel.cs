using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// "¿Olvidaste tu contraseña?": paso 1 correo → paso 2 código + nueva contraseña, o código de recuperación sin internet.
/// Los mensajes no revelan si un correo o usuario existe (ADR 0003).
/// </summary>
public sealed partial class PasswordResetViewModel : ObservableObject, IDialogViewModel
{
    /// <summary>Mensaje que se muestra SIEMPRE tras pedir el código.</summary>
    public const string CodeRequestedMessage = "Si el correo está registrado, recibirás un código en unos minutos. Revisa también la carpeta de correo no deseado.";

    /// <summary>Mensaje único para código inválido, caducado, usado o cuenta inexistente.</summary>
    public const string InvalidCodeMessage = "El código no es válido o ya venció. Revisa que esté bien escrito o pide uno nuevo.";

    /// <summary>Códigos de recuperación restantes a partir de los cuales se avisa.</summary>
    public const int LowRecoveryCodesThreshold = 2;

    private readonly IPasswordResetService _resetService;
    private readonly ILogger<PasswordResetViewModel> _logger;

    /// <summary>Paso actual.</summary>
    [ObservableProperty]
    private PasswordResetStep _step = PasswordResetStep.RequestEmail;

    /// <summary>Correo para el código.</summary>
    [ObservableProperty]
    private string _email = string.Empty;

    /// <summary>Código recibido por correo.</summary>
    [ObservableProperty]
    private string _code = string.Empty;

    /// <summary>Usuario (para el código de recuperación).</summary>
    [ObservableProperty]
    private string _userName = string.Empty;

    /// <summary>Código de recuperación escrito.</summary>
    [ObservableProperty]
    private string _recoveryCode = string.Empty;

    /// <summary>Mensaje informativo.</summary>
    [ObservableProperty]
    private string? _infoMessage;

    /// <summary><c>true</c> si el envío por correo está disponible.</summary>
    [ObservableProperty]
    private bool _isEmailAvailable;

    /// <summary><c>true</c> durante una operación.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCodeCommand), nameof(ConfirmCodeCommand), nameof(ConfirmRecoveryCodeCommand))]
    private bool _isBusy;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="resetService">Servicio de restablecimiento.</param>
    /// <param name="logger">Log técnico.</param>
    public PasswordResetViewModel(IPasswordResetService resetService, ILogger<PasswordResetViewModel> logger)
    {
        _resetService = resetService;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Errores para mostrar en lista.</summary>
    public ObservableCollection<string> ErrorMessages { get; } = [];

    /// <summary>Comprueba si hay correo configurado y elige el paso inicial (la vista lo ejecuta en <c>Loaded</c>).</summary>
    /// <returns>Tarea.</returns>
    [RelayCommand]
    private async Task InitializeAsync()
    {
        try
        {
            IsEmailAvailable = await _resetService.IsEmailResetAvailableAsync();
        }
        catch (Exception ex)
        {
            LogOperationFailed(ex);
            IsEmailAvailable = false;
        }

        if (!IsEmailAvailable)
        {
            Step = PasswordResetStep.RecoveryCode;
            InfoMessage = "El envío de códigos por correo no está configurado en este equipo. Usa uno de tus códigos de recuperación o pide ayuda al administrador.";
        }
    }

    /// <summary>Paso 1: pide el código por correo.</summary>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SendCodeAsync()
    {
        ErrorMessages.Clear();
        if (!AccountRequestValidator.IsValidEmail(Email))
        {
            ErrorMessages.Add("Escribe el correo de tu cuenta, por ejemplo nombre@empresa.com.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            await _resetService.RequestEmailCodeAsync(Email);
            Code = string.Empty;
            Step = PasswordResetStep.EnterCode;
            InfoMessage = CodeRequestedMessage;
        });
    }

    /// <summary>Paso 2: confirma con el código del correo. Parámetro: [nueva, confirmación].</summary>
    /// <param name="passwords">Campos de contraseña.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ConfirmCodeAsync(SecretInputs? passwords)
    {
        if (passwords is null)
        {
            return;
        }

        ErrorMessages.Clear();
        if (string.IsNullOrWhiteSpace(Code))
        {
            ErrorMessages.Add("Escribe el código que recibiste por correo.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var request = new EmailCodeResetRequest(Email, Code.Trim(), passwords.RevealAt(0), passwords.RevealAt(1));
            PasswordResetResult result = await _resetService.ResetWithEmailCodeAsync(request);
            HandleResult(result, passwords);
        });
    }

    /// <summary>Cambia a la alternativa del código de recuperación.</summary>
    [RelayCommand]
    private void UseRecoveryCode()
    {
        ErrorMessages.Clear();
        InfoMessage = "Escribe tu usuario y uno de los códigos de recuperación que guardaste al crear la cuenta. Cada código sirve una sola vez.";
        Step = PasswordResetStep.RecoveryCode;
    }

    /// <summary>Vuelve al paso del correo (si está disponible).</summary>
    [RelayCommand]
    private void UseEmail()
    {
        if (!IsEmailAvailable)
        {
            return;
        }

        ErrorMessages.Clear();
        InfoMessage = null;
        Step = PasswordResetStep.RequestEmail;
    }

    /// <summary>Confirma con un código de recuperación. Parámetro: [nueva, confirmación].</summary>
    /// <param name="passwords">Campos de contraseña.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ConfirmRecoveryCodeAsync(SecretInputs? passwords)
    {
        if (passwords is null)
        {
            return;
        }

        ErrorMessages.Clear();
        if (string.IsNullOrWhiteSpace(UserName) || string.IsNullOrWhiteSpace(RecoveryCode))
        {
            ErrorMessages.Add("Escribe tu usuario y un código de recuperación.");
            return;
        }

        await RunBusyAsync(async () =>
        {
            var request = new RecoveryCodeResetRequest(UserName, RecoveryCode, passwords.RevealAt(0), passwords.RevealAt(1));
            PasswordResetResult result = await _resetService.ResetWithRecoveryCodeAsync(request);
            HandleResult(result, passwords);
        });
    }

    /// <summary>Cierra el diálogo.</summary>
    [RelayCommand]
    private void Cancel()
    {
        Code = string.Empty;
        RecoveryCode = string.Empty;
        CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(Step == PasswordResetStep.Done));
    }

    private bool CanRun() => !IsBusy;

    private void HandleResult(PasswordResetResult result, SecretInputs passwords)
    {
        switch (result.Status)
        {
            case PasswordResetStatus.Success:
                passwords.ClearAll();
                Code = string.Empty;
                RecoveryCode = string.Empty;
                Step = PasswordResetStep.Done;
                InfoMessage = result.RemainingRecoveryCodes is { } remaining && remaining <= LowRecoveryCodesThreshold
                    ? $"Tu contraseña se cambió. Ya puedes iniciar sesión. Atención: te quedan {remaining} códigos de recuperación; genera nuevos desde tu cuenta."
                    : "Tu contraseña se cambió. Ya puedes iniciar sesión.";
                break;
            case PasswordResetStatus.PasswordRejected:
                foreach (string error in result.Errors)
                {
                    ErrorMessages.Add(error);
                }

                break;
            case PasswordResetStatus.TooManyAttempts:
                ErrorMessages.Add("Demasiados intentos. Espera unos minutos antes de volver a intentarlo.");
                break;
            default:
                ErrorMessages.Add(InvalidCodeMessage);
                break;
        }
    }

    private async Task RunBusyAsync(Func<Task> operation)
    {
        IsBusy = true;
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            LogOperationFailed(ex);
            ErrorMessages.Add("No se pudo completar la operación por un problema inesperado. Inténtalo de nuevo.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Error inesperado en el restablecimiento de contraseña.")]
    private partial void LogOperationFailed(Exception exception);
}
