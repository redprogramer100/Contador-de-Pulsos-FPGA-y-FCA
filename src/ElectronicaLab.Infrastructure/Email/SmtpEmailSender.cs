using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Security;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace ElectronicaLab.Infrastructure.Email;

/// <summary>
/// Envío por SMTP con MailKit. TLS obligatorio: <see cref="SecureSocketOptions.SslOnConnect"/> (465) o
/// <see cref="SecureSocketOptions.StartTls"/> (587); nunca <c>None</c> ni <c>Auto</c>. La validación del certificado
/// queda activa (no se sustituye <c>ServerCertificateValidationCallback</c>).
/// </summary>
public sealed partial class SmtpEmailSender : IEmailSender
{
    /// <summary>Puerto estándar de SMTP con TLS implícito.</summary>
    public const int ImplicitTlsPort = 465;

    /// <summary>Tiempo máximo de cada operación de red [ms].</summary>
    public const int TimeoutMilliseconds = 15_000;

    private const string DeliveryFailedMessage = "No se pudo enviar el correo. Revisa la configuración SMTP y la conexión a internet.";

    private readonly ISmtpSettingsStore _settingsStore;
    private readonly ISecretStore _secretStore;
    private readonly ILogger<SmtpEmailSender> _logger;

    /// <summary>Crea el remitente.</summary>
    /// <param name="settingsStore">Configuración SMTP.</param>
    /// <param name="secretStore">Contraseña de aplicación (DPAPI).</param>
    /// <param name="logger">Log técnico.</param>
    public SmtpEmailSender(ISmtpSettingsStore settingsStore, ISecretStore secretStore, ILogger<SmtpEmailSender> logger)
    {
        _settingsStore = settingsStore;
        _secretStore = secretStore;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        (SmtpSettings settings, string password) = await LoadConfigurationAsync(cancellationToken).ConfigureAwait(false)
            ?? throw new EmailDeliveryException("El correo no está configurado.");
        MimeMessage mime = MimeMessageFactory.Create(settings.FromName, settings.FromAddress, message);
        try
        {
            using var client = new SmtpClient { Timeout = TimeoutMilliseconds };
            await ConnectAndAuthenticateAsync(client, settings, password, cancellationToken).ConfigureAwait(false);
            await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
            await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSendFailed(ex, settings.Host, settings.Port);
            throw new EmailDeliveryException(DeliveryFailedMessage, ex);
        }
    }

    /// <inheritdoc />
    public async Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default)
    {
        (SmtpSettings Settings, string Password)? configuration = await LoadConfigurationAsync(cancellationToken).ConfigureAwait(false);
        if (configuration is null)
        {
            return false;
        }

        (SmtpSettings settings, string password) = configuration.Value;
        try
        {
            using var client = new SmtpClient { Timeout = TimeoutMilliseconds };
            await ConnectAndAuthenticateAsync(client, settings, password, cancellationToken).ConfigureAwait(false);
            await client.DisconnectAsync(true, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogSendFailed(ex, settings.Host, settings.Port);
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default) =>
        await LoadConfigurationAsync(cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Elige el modo TLS: implícito en 465 (o si se indica), STARTTLS obligatorio en el resto.</summary>
    /// <param name="settings">Configuración.</param>
    /// <returns>Opción de socket segura.</returns>
    public static SecureSocketOptions SelectSocketOptions(SmtpSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return settings.UseImplicitTls || settings.Port == ImplicitTlsPort ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
    }

    private static async Task ConnectAndAuthenticateAsync(SmtpClient client, SmtpSettings settings, string password, CancellationToken cancellationToken)
    {
        await client.ConnectAsync(settings.Host, settings.Port, SelectSocketOptions(settings), cancellationToken).ConfigureAwait(false);
        await client.AuthenticateAsync(settings.UserName, password, cancellationToken).ConfigureAwait(false);
    }

    private async Task<(SmtpSettings Settings, string Password)?> LoadConfigurationAsync(CancellationToken cancellationToken)
    {
        SmtpSettings? settings = await _settingsStore.GetAsync(cancellationToken).ConfigureAwait(false);
        if (settings is null)
        {
            return null;
        }

        string? password = await _secretStore.GetAsync(SecretNames.SmtpPassword, cancellationToken).ConfigureAwait(false);
        return string.IsNullOrEmpty(password) ? null : (settings, password);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fallo SMTP con {Host}:{Port}.")]
    private partial void LogSendFailed(Exception exception, string host, int port);
}
