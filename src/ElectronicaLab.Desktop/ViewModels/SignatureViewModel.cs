using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Desktop.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Diálogo «Firma electrónica»: el usuario que tiene la sesión iniciada repite su contraseña (en un <c>PasswordBox</c> que
/// llega como <see cref="SecretInputs"/>, nunca como propiedad de texto) y, si quiere, escribe el motivo del cambio. Con la
/// contraseña correcta se cierra con la firma; con una incorrecta se queda abierto y el fallo cuenta para el bloqueo
/// progresivo de la cuenta. Contrato para el diseñador: <c>docs/plan/configuracion-patrones.md</c> §8.
/// </summary>
public sealed partial class SignatureViewModel : ObservableObject, IDialogViewModel
{
    /// <summary>Texto del botón al firmar un guardado.</summary>
    public const string SaveActionText = "Firmar y guardar";

    /// <summary>Texto del botón al firmar la restauración de una copia.</summary>
    public const string RestoreActionText = "Firmar y restaurar";

    /// <summary>Texto del botón al firmar la eliminación de un instrumento.</summary>
    public const string DeleteActionText = "Firmar y eliminar";

    /// <summary>Mensaje si el servicio de firma falla por un problema técnico (BD bloqueada, disco…; QA2-015).</summary>
    public const string UnexpectedErrorMessage = "No se pudo comprobar la firma por un problema técnico. No se guardó nada; inténtalo de nuevo en unos segundos.";

    private readonly IElectronicSignatureService _signatureService;
    private readonly ISessionService _sessionService;
    private readonly ILogger<SignatureViewModel> _logger;

    /// <summary>Qué se firma (p. ej. «Guardar la biblioteca de instrumentos»).</summary>
    [ObservableProperty]
    private string _meaning = string.Empty;

    /// <summary>Texto del botón de firmar, con el verbo de la operación («Firmar y guardar», «Firmar y restaurar»…).</summary>
    [ObservableProperty]
    private string _actionText = SaveActionText;

    /// <summary>Resumen de lo que se va a firmar (cambios), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _description;

    /// <summary>Motivo del cambio (opcional; p. ej. «Renovación del certificado N.º LP-CI-FL-0008-2026»).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReasonLengthText), nameof(IsReasonTooLong))]
    private string _reason = string.Empty;

    /// <summary>Por qué no se firmó (contraseña incorrecta, bloqueo…), o <c>null</c>.</summary>
    [ObservableProperty]
    private string? _errorMessage;

    /// <summary><c>true</c> mientras se comprueba la contraseña.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignCommand))]
    private bool _isBusy;

    /// <summary><c>true</c> si la cuenta quedó bloqueada o la sesión terminó: ya no se puede firmar (solo cancelar).</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SignCommand))]
    private bool _isLockedOut;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="signatureService">Firma electrónica (PBKDF2 + bloqueo progresivo).</param>
    /// <param name="sessionService">Usuario que firma.</param>
    /// <param name="logger">Log técnico (sin contraseñas); opcional en pruebas.</param>
    public SignatureViewModel(IElectronicSignatureService signatureService, ISessionService sessionService, ILogger<SignatureViewModel>? logger = null)
    {
        _signatureService = signatureService;
        _sessionService = sessionService;
        _logger = logger ?? NullLogger<SignatureViewModel>.Instance;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Usuario de la sesión (quien firma).</summary>
    public string UserName => _sessionService.Current?.UserName ?? string.Empty;

    /// <summary>Longitud máxima del motivo (para <c>TextBox.MaxLength</c>, con <c>x:Static</c>).</summary>
    public static int ReasonMaxLength => ElectronicSignatureRules.MaxReasonLength;

    /// <summary>Contador del motivo («12/160»).</summary>
    public string ReasonLengthText => string.Create(CultureInfo.CurrentCulture, $"{Reason.Length}/{ReasonMaxLength}");

    /// <summary><c>true</c> si el motivo supera el máximo (borde rojo).</summary>
    public bool IsReasonTooLong => Reason.Length > ReasonMaxLength;

    /// <summary>Firma emitida (solo después de cerrar con <c>true</c>).</summary>
    public ElectronicSignature? Signature { get; private set; }

    /// <summary>Prepara el diálogo (lo llama <c>WindowService</c> antes de mostrarlo).</summary>
    /// <param name="meaning">Qué se firma.</param>
    /// <param name="description">Resumen de los cambios.</param>
    /// <param name="actionText">Texto del botón (por defecto <see cref="SaveActionText"/>).</param>
    public void Configure(string meaning, string description, string actionText = SaveActionText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(meaning);
        ArgumentException.ThrowIfNullOrWhiteSpace(actionText);
        Meaning = meaning;
        Description = description;
        ActionText = actionText;
    }

    /// <summary>Comprueba la contraseña y, si es correcta, firma y cierra. Parámetro: [contraseña].</summary>
    /// <param name="password">Campo de contraseña.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanSign))]
    private async Task SignAsync(SecretInputs? password)
    {
        if (password is null)
        {
            return;
        }

        ErrorMessage = null;
        IsBusy = true;
        try
        {
            ElectronicSignatureResult result = await _signatureService.SignAsync(password.RevealAt(0), Meaning, Reason).ConfigureAwait(true);
            if (result.Succeeded)
            {
                Signature = result.Signature;
                CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));
                return;
            }

            ErrorMessage = result.ErrorMessage;
            IsLockedOut = result.Status is ElectronicSignatureStatus.LockedOut or ElectronicSignatureStatus.SessionEnded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // BD bloqueada, fallo de disco o de la auditoría: el diálogo sigue abierto y se puede reintentar (QA2-015).
            LogSignFailed(ex);
            ErrorMessage = UnexpectedErrorMessage;
        }
        finally
        {
            // La contraseña no se queda en el campo: con un error se vuelve a escribir.
            password.ClearAll();
            IsBusy = false;
        }
    }

    /// <summary>Cierra sin firmar: no se guarda nada.</summary>
    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(false));

    private bool CanSign() => !IsBusy && !IsLockedOut;

    [LoggerMessage(Level = LogLevel.Error, Message = "Falló el servicio de firma electrónica; no se firmó.")]
    private partial void LogSignFailed(Exception exception);
}
