#if DEBUG
using System.Globalization;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace ElectronicaLab.Infrastructure.Email;

/// <summary>
/// SOLO DEBUG (no existe en Release): guarda cada correo como <c>.eml</c> en <c>%LOCALAPPDATA%\ElectronicaLab\dev-mail\</c>
/// para probar el flujo sin servidor. Si además hay SMTP configurado, también lo envía de verdad (para probar la pantalla
/// de configuración SMTP en desarrollo).
/// </summary>
public sealed partial class DevelopmentFileEmailSender : IEmailSender
{
    private readonly SmtpEmailSender _smtpSender;
    private readonly ISmtpSettingsStore _settingsStore;
    private readonly StoragePaths _paths;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<DevelopmentFileEmailSender> _logger;

    /// <summary>Crea el remitente de desarrollo.</summary>
    /// <param name="smtpSender">Remitente SMTP real.</param>
    /// <param name="settingsStore">Configuración SMTP (remitente).</param>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="timeProvider">Reloj (nombre del archivo).</param>
    /// <param name="logger">Log técnico.</param>
    public DevelopmentFileEmailSender(SmtpEmailSender smtpSender, ISmtpSettingsStore settingsStore, StoragePaths paths, TimeProvider timeProvider, ILogger<DevelopmentFileEmailSender> logger)
    {
        _smtpSender = smtpSender;
        _settingsStore = settingsStore;
        _paths = paths;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        SmtpSettings? settings = await _settingsStore.GetAsync(cancellationToken).ConfigureAwait(false);
        MimeMessage mime = MimeMessageFactory.Create(
            settings?.FromName ?? MimeMessageFactory.DefaultFromName,
            settings?.FromAddress ?? MimeMessageFactory.DevelopmentFromAddress,
            message);

        Directory.CreateDirectory(_paths.DevelopmentMailDirectory);
        string fileName = _timeProvider.GetLocalNow().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8] + ".eml";
        string path = Path.Combine(_paths.DevelopmentMailDirectory, fileName);
        await mime.WriteToAsync(path, cancellationToken).ConfigureAwait(false);
        LogSaved(path);

        if (await _smtpSender.IsConfiguredAsync(cancellationToken).ConfigureAwait(false))
        {
            await _smtpSender.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task<bool> TestConnectionAsync(CancellationToken cancellationToken = default) => _smtpSender.TestConnectionAsync(cancellationToken);

    /// <inheritdoc />
    public Task<bool> IsConfiguredAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

    [LoggerMessage(Level = LogLevel.Information, Message = "DEBUG: correo de desarrollo guardado en {Path}.")]
    private partial void LogSaved(string path);
}
#endif
