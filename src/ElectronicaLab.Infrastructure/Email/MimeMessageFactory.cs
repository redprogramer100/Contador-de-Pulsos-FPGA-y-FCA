using ElectronicaLab.Application.Email;
using MimeKit;

namespace ElectronicaLab.Infrastructure.Email;

/// <summary>Convierte un <see cref="EmailMessage"/> en <see cref="MimeMessage"/> (texto plano + HTML opcional).</summary>
public static class MimeMessageFactory
{
    /// <summary>Remitente por defecto cuando no hay SMTP configurado (solo correos de desarrollo).</summary>
    public const string DevelopmentFromAddress = "no-responder@electronicalab.invalid";

    /// <summary>Nombre del remitente por defecto.</summary>
    public const string DefaultFromName = "Electrónica Lab";

    /// <summary>Crea el mensaje MIME.</summary>
    /// <param name="fromName">Nombre del remitente.</param>
    /// <param name="fromAddress">Correo del remitente.</param>
    /// <param name="message">Mensaje de la aplicación.</param>
    /// <returns>Mensaje MIME listo para enviar o guardar.</returns>
    public static MimeMessage Create(string fromName, string fromAddress, EmailMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(string.IsNullOrWhiteSpace(fromName) ? DefaultFromName : fromName, fromAddress));
        mime.To.Add(new MailboxAddress(message.ToName ?? string.Empty, message.ToAddress));
        mime.Subject = message.Subject;
        var body = new BodyBuilder { TextBody = message.PlainTextBody };
        if (!string.IsNullOrWhiteSpace(message.HtmlBody))
        {
            body.HtmlBody = message.HtmlBody;
        }

        mime.Body = body.ToMessageBody();
        return mime;
    }
}
