using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Desktop.Services;

/// <summary>
/// Reacciona al fin de sesión que no inició el propio usuario (inactividad o cambio de seguridad): vuelve al Login (al
/// cerrarse el panel, el asistente detiene la fila en curso) y explica el motivo. El evento llega desde un temporizador,
/// por eso se pasa al hilo de UI.
/// </summary>
public sealed partial class SessionCoordinator : IDisposable
{
    private readonly ISessionService _sessionService;
    private readonly IWindowService _windowService;
    private readonly IDialogService _dialogService;
    private readonly IUiDispatcher _dispatcher;
    private readonly SecurityOptions _securityOptions;
    private readonly ILogger<SessionCoordinator> _logger;
    private bool _started;

    /// <summary>Crea el coordinador.</summary>
    /// <param name="sessionService">Sesión.</param>
    /// <param name="windowService">Navegación.</param>
    /// <param name="dialogService">Mensajes.</param>
    /// <param name="dispatcher">Hilo de UI.</param>
    /// <param name="securityOptions">Minutos de inactividad (para el mensaje).</param>
    /// <param name="logger">Log técnico.</param>
    public SessionCoordinator(
        ISessionService sessionService,
        IWindowService windowService,
        IDialogService dialogService,
        IUiDispatcher dispatcher,
        IOptions<SecurityOptions> securityOptions,
        ILogger<SessionCoordinator> logger)
    {
        ArgumentNullException.ThrowIfNull(securityOptions);
        _sessionService = sessionService;
        _windowService = windowService;
        _dialogService = dialogService;
        _dispatcher = dispatcher;
        _securityOptions = securityOptions.Value;
        _logger = logger;
    }

    /// <summary>Empieza a escuchar el fin de sesión.</summary>
    public void Start()
    {
        if (!_started)
        {
            _sessionService.SessionEnded += OnSessionEnded;
            _started = true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_started)
        {
            _sessionService.SessionEnded -= OnSessionEnded;
            _started = false;
        }
    }

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        if (e.Reason is not (SessionEndReason.IdleTimeout or SessionEndReason.SecurityChange))
        {
            return;
        }

        _dispatcher.Post(() => ReturnToLogin(e.Reason));
    }

    private void ReturnToLogin(SessionEndReason reason)
    {
        LogReturningToLogin(reason);
        _windowService.ShowLogin();
        string message = reason == SessionEndReason.IdleTimeout
            ? $"Tu sesión se cerró tras {_securityOptions.SessionIdleTimeoutMinutes} minutos sin actividad. Vuelve a iniciar sesión para continuar."
            : "Tu sesión se cerró por un cambio de seguridad. Vuelve a iniciar sesión.";
        _dialogService.ShowMessage("Sesión cerrada", message);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sesión cerrada sin acción del usuario ({Reason}); se vuelve al Login.")]
    private partial void LogReturningToLogin(SessionEndReason reason);
}
