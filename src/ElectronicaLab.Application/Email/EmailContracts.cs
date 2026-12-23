namespace ElectronicaLab.Application.Email;

/// <summary>Mensaje de correo saliente.</summary>
/// <param name="ToAddress">Destinatario.</param>
/// <param name="ToName">Nombre del destinatario (opcional).</param>
/// <param name="Subject">Asunto.</param>
/// <param name="PlainTextBody">Cuerpo en texto plano (obligatorio).</param>
/// <param name="HtmlBody">Cuerpo HTML opcional (sin recursos remotos ni enlaces externos).</param>
public sealed record EmailMessage(string ToAddress, string? ToName, string Subject, string PlainTextBody, string? HtmlBody = null)
{
    /// <summary>Evita volcar el cuerpo (puede contener un código) en logs.</summary>
    /// <returns>Representación segura.</returns>
    public override string ToString() => $"EmailMessage {{ Subject = {Subject} }}";
}

/// <summary>
/// Envío de correo. Release: <c>SmtpEmailSender</c> (MailKit, TLS obligatorio: <c>SslOnConnect</c> en 465 o <c>StartTls</c> en 587,
/// nunca <c>None</c>/<c>Auto</c>; validación de certificado activa). DEBUG: <c>DevelopmentEmailSender</c> escribe el mensaje
/// en un archivo de la carpeta de datos; su registro en DI va dentro de <c>#if DEBUG</c> para que no exista en Release.
/// </summary>
public interface IEmailSender
{
    /// <summary>Envía el mensaje. Lanza <see cref="EmailDeliveryException"/> si falla (sin detalles sensibles en el mensaje).</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);

    /// <summary>Prueba la conexión y autenticación SMTP (botón "Probar" en la configuración del admin).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si conecta y autentica.</returns>
    Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Indica si el envío está disponible (SMTP configurado con contraseña, o el remitente de desarrollo en DEBUG).
    /// Añadido en la iteración 1 para que <c>IPasswordResetService.IsEmailResetAvailableAsync</c> no dependa de cómo se envía.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si se puede enviar correo.</returns>
    Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default);
}

/// <summary>Fallo de envío de correo.</summary>
public sealed class EmailDeliveryException : Exception
{
    /// <summary>Crea la excepción.</summary>
    public EmailDeliveryException()
    {
    }

    /// <summary>Crea la excepción con mensaje.</summary>
    /// <param name="message">Mensaje.</param>
    public EmailDeliveryException(string message)
        : base(message)
    {
    }

    /// <summary>Crea la excepción con mensaje y causa.</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="innerException">Causa.</param>
    public EmailDeliveryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Configuración SMTP editable por el administrador (sin la contraseña, que va a <see cref="Security.ISecretStore"/>).</summary>
/// <param name="Host">Servidor (p. ej. smtp.gmail.com).</param>
/// <param name="Port">Puerto (465 o 587).</param>
/// <param name="UseImplicitTls"><c>true</c> = TLS directo (465); <c>false</c> = STARTTLS obligatorio (587).</param>
/// <param name="UserName">Usuario SMTP.</param>
/// <param name="FromAddress">Remitente.</param>
/// <param name="FromName">Nombre del remitente (por defecto "Electrónica Lab").</param>
public sealed record SmtpSettings(string Host, int Port, bool UseImplicitTls, string UserName, string FromAddress, string FromName);

/// <summary>Lectura/escritura de la configuración SMTP (archivo JSON en la carpeta de datos + contraseña DPAPI).</summary>
public interface ISmtpSettingsStore
{
    /// <summary>Configuración actual o <c>null</c> si no está configurado.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<SmtpSettings?> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>Guarda la configuración; si <paramref name="appPassword"/> no es <c>null</c>, la cifra con DPAPI. Solo administradores; se audita.</summary>
    /// <param name="settings">Configuración.</param>
    /// <param name="appPassword">Contraseña de aplicación (o <c>null</c> para conservar la actual).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SaveAsync(SmtpSettings settings, string? appPassword, CancellationToken cancellationToken = default);
}
