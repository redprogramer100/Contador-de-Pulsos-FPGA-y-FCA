using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Cambio de contraseña propia (obligatorio tras una contraseña temporal, u opcional desde el panel).</summary>
public sealed partial class ChangePasswordViewModel : ObservableObject, IDialogViewModel
{
    private readonly IAccountService _accountService;
    private readonly ILogger<ChangePasswordViewModel> _logger;

    /// <summary><c>true</c> durante el cambio.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ChangeCommand))]
    private bool _isBusy;

    /// <summary><c>true</c> si el cambio es obligatorio para continuar.</summary>
    [ObservableProperty]
    private bool _isMandatory;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="accountService">Servicio de cuenta.</param>
    /// <param name="logger">Log técnico.</param>
    public ChangePasswordViewModel(IAccountService accountService, ILogger<ChangePasswordViewModel> logger)
    {
        _accountService = accountService;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Errores para mostrar en lista.</summary>
    public ObservableCollection<string> ErrorMessages { get; } = [];

    /// <summary>Cambia la contraseña. Parámetro: [actual, nueva, confirmación].</summary>
    /// <param name="passwords">Campos de contraseña.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task ChangeAsync(SecretInputs? passwords)
    {
        if (passwords is null)
        {
            return;
        }

        ErrorMessages.Clear();
        IsBusy = true;
        try
        {
            var request = new ChangePasswordRequest(passwords.RevealAt(0), passwords.RevealAt(1), passwords.RevealAt(2));
            PasswordOperationResult result = await _accountService.ChangePasswordAsync(request);
            if (result.Succeeded)
            {
                passwords.ClearAll();
                CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));
                return;
            }

            foreach (string error in result.Errors)
            {
                ErrorMessages.Add(error);
            }
        }
        catch (Exception ex)
        {
            LogChangeFailed(ex);
            ErrorMessages.Add("No se pudo cambiar la contraseña por un problema inesperado. Inténtalo de nuevo.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Cierra sin cambiar.</summary>
    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(false));

    private bool CanChange() => !IsBusy;

    [LoggerMessage(Level = LogLevel.Error, Message = "Error inesperado al cambiar la contraseña.")]
    private partial void LogChangeFailed(Exception exception);
}
