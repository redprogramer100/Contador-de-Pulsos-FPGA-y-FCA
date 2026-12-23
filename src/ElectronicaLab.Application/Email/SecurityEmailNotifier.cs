using System.Globalization;
using System.Net;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Application.Email;

/// <summary>
/// Compone y envía en segundo plano los correos de seguridad (código de restablecimiento y aviso de cambio de contraseña).
/// El envío nunca bloquea ni hace fallar el caso de uso: un error se registra en el log sin el cuerpo del mensaje.
/// </summary>
/// <remarks>
/// El HTML sale de las plantillas del diseñador (<see cref="IEmailTemplateRenderer"/>); el HTML sencillo del código queda
/// solo como reserva si la plantilla no está disponible.
/// </remarks>
public sealed partial class SecurityEmailNotifier
{
    private static readonly CultureInfo DisplayCulture = CultureInfo.GetCultureInfo("es-BO");

    private readonly IEmailSender _emailSender;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SecurityEmailNotifier> _logger;
    private readonly IEmailTemplateRenderer? _templates;
    private readonly object _sync = new();
    private readonly List<Task> _pending = [];

    /// <summary>Crea el notificador.</summary>
    /// <param name="emailSender">Remitente de correo.</param>
    /// <param name="timeProvider">Reloj (fecha del aviso).</param>
    /// <param name="logger">Log técnico.</param>
    /// <param name="templates">Plantillas HTML del diseñador (QA-014); si falta, se usa el HTML sencillo de reserva.</param>
    public SecurityEmailNotifier(IEmailSender emailSender, TimeProvider timeProvider, ILogger<SecurityEmailNotifier> logger, IEmailTemplateRenderer? templates = null)
    {
        _templates = templates;
        _emailSender = emailSender;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Encola el envío del código de restablecimiento.</summary>
    /// <param name="toAddress">Correo del usuario.</param>
    /// <param name="userName">Nombre del usuario.</param>
    /// <param name="code">Código en claro (solo viaja en el correo; nunca se registra).</param>
    /// <param name="lifetimeMinutes">Minutos de validez.</param>
    public void QueueResetCode(string toAddress, string userName, string code, int lifetimeMinutes)
    {
        string plain =
            $"Hola {userName}:\r\n\r\n" +
            $"Tu código para restablecer la contraseña de Electrónica Lab es: {code}\r\n\r\n" +
            $"Vence en {lifetimeMinutes} minutos y solo se puede usar una vez.\r\n" +
            "Si no lo pediste, ignora este mensaje: tu contraseña no ha cambiado.\r\n\r\n" +
            "Electrónica Lab";
        string html = RenderTemplate(
            IEmailTemplateRenderer.ResetCodeTemplate,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["UserName"] = userName,
                ["Code"] = code,
                ["LifetimeMinutes"] = lifetimeMinutes.ToString(DisplayCulture),
            }) ??
            $"<p>Hola {WebUtility.HtmlEncode(userName)}:</p>" +
            "<p>Tu código para restablecer la contraseña de Electrónica Lab es:</p>" +
            $"<p style=\"font-size:24px;font-weight:bold;letter-spacing:4px\">{WebUtility.HtmlEncode(code)}</p>" +
            $"<p>Vence en {lifetimeMinutes} minutos y solo se puede usar una vez.</p>" +
            "<p>Si no lo pediste, ignora este mensaje: tu contraseña no ha cambiado.</p><p>Electrónica Lab</p>";
        Queue(new EmailMessage(toAddress, userName, "Código para restablecer tu contraseña", plain, html), "codigo-restablecimiento");
    }

    /// <summary>Encola el aviso "tu contraseña cambió".</summary>
    /// <param name="toAddress">Correo del usuario.</param>
    /// <param name="userName">Nombre del usuario.</param>
    public void QueuePasswordChanged(string toAddress, string userName)
    {
        string when = _timeProvider.GetLocalNow().ToString("dd/MM/yyyy HH:mm", DisplayCulture);
        string machine = Environment.MachineName;
        string plain =
            $"Hola {userName}:\r\n\r\n" +
            $"Tu contraseña de Electrónica Lab cambió el {when} en el equipo {machine}.\r\n" +
            "Si no fuiste tú, avisa al administrador cuanto antes.\r\n\r\n" +
            "Electrónica Lab";
        string html = RenderTemplate(
            IEmailTemplateRenderer.PasswordChangedTemplate,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["UserName"] = userName,
                ["When"] = when,
                ["Machine"] = machine,
            }) ??
            $"<p>Hola {WebUtility.HtmlEncode(userName)}:</p>" +
            $"<p>Tu contraseña de Electrónica Lab cambió el <strong>{when}</strong> en el equipo <strong>{WebUtility.HtmlEncode(machine)}</strong>.</p>" +
            "<p>Si no fuiste tú, avisa al administrador cuanto antes.</p><p>Electrónica Lab</p>";
        Queue(new EmailMessage(toAddress, userName, "Tu contraseña de Electrónica Lab cambió", plain, html), "aviso-cambio");
    }

    /// <summary>Espera a que terminen los envíos pendientes (pruebas y cierre ordenado de la app).</summary>
    /// <returns>Tarea que termina cuando no quedan envíos en curso.</returns>
    public Task WhenAllDeliveredAsync()
    {
        lock (_sync)
        {
            return Task.WhenAll(_pending.ToArray());
        }
    }

    private string? RenderTemplate(string templateName, IReadOnlyDictionary<string, string> values)
    {
        try
        {
            return _templates?.Render(templateName, values);
        }
        catch (InvalidOperationException ex)
        {
            // Una plantilla defectuosa no debe impedir el envío: se usa el HTML de reserva.
            LogTemplateFailed(ex, templateName);
            return null;
        }
    }

    private void Queue(EmailMessage message, string kind)
    {
        Task delivery = Task.Run(() => DeliverAsync(message, kind));
        lock (_sync)
        {
            _pending.RemoveAll(task => task.IsCompleted);
            _pending.Add(delivery);
        }
    }

    private async Task DeliverAsync(EmailMessage message, string kind)
    {
        try
        {
            if (!await _emailSender.IsConfiguredAsync().ConfigureAwait(false))
            {
                LogNotConfigured(kind);
                return;
            }

            await _emailSender.SendAsync(message).ConfigureAwait(false);
            LogSent(kind);
        }
        catch (EmailDeliveryException ex)
        {
            LogDeliveryFailed(ex, kind);
        }
        catch (OperationCanceledException ex)
        {
            LogDeliveryCancelled(ex, kind);
        }
        catch (Exception ex)
        {
            // Envío en segundo plano: cualquier fallo inesperado se registra y no debe tumbar la aplicación.
            LogUnexpectedError(ex, kind);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Correo de tipo {Kind} no enviado: el correo no está configurado.")]
    private partial void LogNotConfigured(string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo usar la plantilla de correo {Template}; se envía el HTML de reserva.")]
    private partial void LogTemplateFailed(Exception exception, string template);

    [LoggerMessage(Level = LogLevel.Information, Message = "Correo de tipo {Kind} enviado.")]
    private partial void LogSent(string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo enviar el correo de tipo {Kind}.")]
    private partial void LogDeliveryFailed(Exception exception, string kind);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Envío de correo de tipo {Kind} cancelado.")]
    private partial void LogDeliveryCancelled(Exception exception, string kind);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error inesperado al enviar el correo de tipo {Kind}.")]
    private partial void LogUnexpectedError(Exception exception, string kind);
}
