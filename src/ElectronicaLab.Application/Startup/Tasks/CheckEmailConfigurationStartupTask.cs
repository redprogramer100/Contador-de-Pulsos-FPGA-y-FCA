using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Domain.Measurement;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Startup.Tasks;

/// <summary>Paso no crítico: avisa al administrador si el correo (restablecimiento) no está configurado.</summary>
public sealed class CheckEmailConfigurationStartupTask : IStartupTask
{
    private readonly IEmailSender _emailSender;
    private readonly ISessionService _sessionService;

    /// <summary>Crea el paso.</summary>
    /// <param name="emailSender">Remitente.</param>
    /// <param name="sessionService">Sesión actual.</param>
    public CheckEmailConfigurationStartupTask(IEmailSender emailSender, ISessionService sessionService)
    {
        _emailSender = emailSender;
        _sessionService = sessionService;
    }

    /// <inheritdoc />
    public int Order => StartupTaskOrder.EmailConfiguration;

    /// <inheritdoc />
    public double Weight => 1;

    /// <inheritdoc />
    public string Description => "Comprobando la configuración del correo…";

    /// <inheritdoc />
    public bool IsCritical => false;

    /// <inheritdoc />
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        bool configured = await _emailSender.IsConfiguredAsync(cancellationToken).ConfigureAwait(false);
        if (!configured && _sessionService.IsInRole(UserRole.Administrator))
        {
            throw new InvalidOperationException("El correo SMTP no está configurado: el restablecimiento por correo no está disponible.");
        }
    }
}
