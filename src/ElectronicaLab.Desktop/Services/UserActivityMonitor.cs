using System.Windows.Input;
using ElectronicaLab.Application.Session;

namespace ElectronicaLab.Desktop.Services;

/// <summary>
/// Registra actividad del usuario (teclado y ratón) en <see cref="ISessionService"/> para el cierre por inactividad.
/// Limitado a una vez por segundo para no hacer trabajo en cada movimiento del ratón.
/// </summary>
public sealed class UserActivityMonitor : IDisposable
{
    /// <summary>Intervalo mínimo entre registros [ms].</summary>
    public const long ThrottleMilliseconds = 1000;

    private readonly ISessionService _sessionService;
    private InputManager? _inputManager;
    private long _lastRecordedTick;

    /// <summary>Crea el monitor.</summary>
    /// <param name="sessionService">Sesión.</param>
    public UserActivityMonitor(ISessionService sessionService)
    {
        _sessionService = sessionService;
    }

    /// <summary>Empieza a escuchar la entrada (llamar en el hilo de UI).</summary>
    public void Start()
    {
        if (_inputManager is null)
        {
            _inputManager = InputManager.Current;
            _inputManager.PreProcessInput += OnPreProcessInput;
        }
    }

    /// <summary>Deja de escuchar. Debe llamarse en el hilo de UI (App.OnExit lo hace antes de detener el host).</summary>
    public void Dispose()
    {
        InputManager? inputManager = _inputManager;

        // Desde otro hilo (p. ej. al desechar el contenedor) no se toca WPF: el proceso ya está terminando.
        if (inputManager is not null && inputManager.Dispatcher.CheckAccess())
        {
            inputManager.PreProcessInput -= OnPreProcessInput;
            _inputManager = null;
        }
    }

    private void OnPreProcessInput(object sender, PreProcessInputEventArgs e)
    {
        if (e.StagingItem.Input is not (KeyboardEventArgs or MouseEventArgs or TouchEventArgs))
        {
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastRecordedTick >= ThrottleMilliseconds)
        {
            _lastRecordedTick = now;
            _sessionService.RecordActivity();
        }
    }
}
