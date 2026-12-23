using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>Configuración SMTP (solo administrador): servidor, puerto, usuario, contraseña de aplicación y remitente.</summary>
public sealed partial class SmtpSettingsViewModel : ObservableObject, IDialogViewModel
{
    /// <summary>Puerto STARTTLS habitual.</summary>
    public const int StartTlsPort = 587;

    /// <summary>Puerto TLS implícito habitual.</summary>
    public const int ImplicitTlsPort = 465;

    private readonly ISmtpSettingsStore _settingsStore;
    private readonly IEmailSender _emailSender;
    private readonly ISessionService _sessionService;
    private readonly ILogger<SmtpSettingsViewModel> _logger;

    /// <summary>Servidor SMTP.</summary>
    [ObservableProperty]
    private string _host = string.Empty;

    /// <summary>Puerto.</summary>
    [ObservableProperty]
    private int _port = StartTlsPort;

    /// <summary>TLS directo (465) en vez de STARTTLS (587).</summary>
    [ObservableProperty]
    private bool _useImplicitTls;

    /// <summary>Usuario de la cuenta SMTP.</summary>
    [ObservableProperty]
    private string _smtpUserName = string.Empty;

    /// <summary>Correo remitente.</summary>
    [ObservableProperty]
    private string _fromAddress = string.Empty;

    /// <summary>Nombre del remitente.</summary>
    [ObservableProperty]
    private string _fromName = "Electrónica Lab";

    /// <summary>Mensaje informativo.</summary>
    [ObservableProperty]
    private string? _infoMessage;

    /// <summary><c>true</c> durante una operación.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand), nameof(SendTestEmailCommand))]
    private bool _isBusy;

    /// <summary>Crea el ViewModel.</summary>
    /// <param name="settingsStore">Configuración SMTP.</param>
    /// <param name="emailSender">Remitente (correo de prueba).</param>
    /// <param name="sessionService">Sesión (destinatario de la prueba y rol).</param>
    /// <param name="logger">Log técnico.</param>
    public SmtpSettingsViewModel(ISmtpSettingsStore settingsStore, IEmailSender emailSender, ISessionService sessionService, ILogger<SmtpSettingsViewModel> logger)
    {
        _settingsStore = settingsStore;
        _emailSender = emailSender;
        _sessionService = sessionService;
        _logger = logger;
    }

    /// <inheritdoc />
    public event EventHandler<DialogCloseRequestedEventArgs>? CloseRequested;

    /// <summary>Errores para mostrar en lista.</summary>
    public ObservableCollection<string> ErrorMessages { get; } = [];

    /// <summary>Carga la configuración actual (la vista lo ejecuta en <c>Loaded</c>).</summary>
    /// <returns>Tarea.</returns>
    [RelayCommand]
    private async Task LoadAsync()
    {
        SmtpSettings? settings;
        try
        {
            settings = await _settingsStore.GetAsync();
        }
        catch (Exception ex)
        {
            LogOperationFailed(ex);
            ErrorMessages.Add("No se pudo leer la configuración del correo. Cierra otros programas que puedan tenerla abierta e inténtalo de nuevo.");
            return;
        }

        if (settings is null)
        {
            InfoMessage = "El correo aún no está configurado. Para Gmail usa smtp.gmail.com, puerto 587 y una contraseña de aplicación.";
            return;
        }

        Host = settings.Host;
        Port = settings.Port;
        UseImplicitTls = settings.UseImplicitTls;
        SmtpUserName = settings.UserName;
        FromAddress = settings.FromAddress;
        FromName = settings.FromName;
        InfoMessage = "Deja la contraseña vacía para conservar la que ya está guardada.";
    }

    /// <summary>Guarda la configuración. Parámetro: [contraseña de aplicación] (vacía = conservar).</summary>
    /// <param name="passwords">Campo de contraseña.</param>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SaveAsync(SecretInputs? passwords)
    {
        ErrorMessages.Clear();
        if (!_sessionService.IsInRole(UserRole.Administrator))
        {
            ErrorMessages.Add("Solo un administrador puede cambiar la configuración del correo.");
            return;
        }

        IsBusy = true;
        try
        {
            string password = passwords?.RevealAt(0) ?? string.Empty;
            var settings = new SmtpSettings(Host, Port, UseImplicitTls, SmtpUserName, FromAddress, FromName);
            await _settingsStore.SaveAsync(settings, password.Length == 0 ? null : password);
            passwords?.ClearAll();
            InfoMessage = "Configuración guardada. Pulsa «Enviar correo de prueba» para comprobarla.";
        }
        catch (ArgumentException ex)
        {
            ErrorMessages.Add(ex.Message.Split(" (Parameter", StringSplitOptions.None)[0]);
        }
        catch (Exception ex)
        {
            LogOperationFailed(ex);
            ErrorMessages.Add("No se pudo guardar la configuración. Inténtalo de nuevo.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Envía un correo de prueba al administrador actual.</summary>
    /// <returns>Tarea.</returns>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SendTestEmailAsync()
    {
        ErrorMessages.Clear();
        string? to = _sessionService.Current?.Email;
        if (string.IsNullOrWhiteSpace(to))
        {
            ErrorMessages.Add("Tu sesión ha terminado. Vuelve a iniciar sesión.");
            return;
        }

        IsBusy = true;
        try
        {
            var message = new EmailMessage(
                to,
                _sessionService.Current?.UserName,
                "Correo de prueba de Electrónica Lab",
                "Si lees este mensaje, la configuración de correo de Electrónica Lab funciona correctamente.");
            await _emailSender.SendAsync(message);
            InfoMessage = $"Correo de prueba enviado a {to}. Revisa tu bandeja de entrada.";
        }
        catch (EmailDeliveryException ex)
        {
            ErrorMessages.Add(ex.Message);
        }
        catch (Exception ex)
        {
            LogOperationFailed(ex);
            ErrorMessages.Add("No se pudo enviar el correo de prueba. Revisa los datos y la conexión a internet.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Cierra el diálogo.</summary>
    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, new DialogCloseRequestedEventArgs(true));

    private bool CanRun() => !IsBusy;

    partial void OnPortChanged(int value)
    {
        // Ayuda: los puertos estándar determinan el modo TLS.
        if (value == ImplicitTlsPort)
        {
            UseImplicitTls = true;
        }
        else if (value == StartTlsPort)
        {
            UseImplicitTls = false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Error en la configuración SMTP.")]
    private partial void LogOperationFailed(Exception exception);
}
