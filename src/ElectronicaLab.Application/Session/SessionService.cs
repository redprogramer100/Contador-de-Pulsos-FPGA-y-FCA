using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Session;

/// <summary>
/// Sesión del usuario actual con cierre automático por inactividad (ADR 0003). Un temporizador del
/// <see cref="TimeProvider"/> revisa periódicamente el tiempo desde la última actividad registrada.
/// Mientras hay una medición en curso, el panel llama a <see cref="RecordActivity"/> para no cortar una calibración.
/// </summary>
public sealed partial class SessionService : ISessionService, IDisposable
{
    /// <summary>Cada cuánto se revisa la inactividad.</summary>
    public static readonly TimeSpan IdleCheckInterval = TimeSpan.FromSeconds(10);

    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SessionService> _logger;
    private readonly TimeSpan _idleTimeout;
    private UserSession? _current;
    private DateTimeOffset _lastActivityUtc;
    private ITimer? _idleTimer;

    /// <summary>Crea el servicio.</summary>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="options">Opciones (minutos de inactividad; 0 = desactivado).</param>
    /// <param name="logger">Log técnico.</param>
    public SessionService(TimeProvider timeProvider, IOptions<SecurityOptions> options, ILogger<SessionService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _timeProvider = timeProvider;
        _logger = logger;
        _idleTimeout = TimeSpan.FromMinutes(options.Value.SessionIdleTimeoutMinutes);
    }

    /// <inheritdoc />
    public event EventHandler<SessionEndedEventArgs>? SessionEnded;

    /// <inheritdoc />
    public UserSession? Current
    {
        get
        {
            lock (_sync)
            {
                return _current;
            }
        }
    }

    /// <inheritdoc />
    public bool IsAuthenticated => Current is not null;

    /// <inheritdoc />
    public bool IsInRole(UserRole role)
    {
        UserSession? session = Current;
        return session is not null && (session.Role == role || session.Role == UserRole.Administrator);
    }

    /// <inheritdoc />
    public void BeginSession(UserSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        lock (_sync)
        {
            _current = session;
            _lastActivityUtc = _timeProvider.GetUtcNow();
            _idleTimer?.Dispose();
            _idleTimer = _idleTimeout > TimeSpan.Zero
                ? _timeProvider.CreateTimer(_ => CheckIdle(), null, IdleCheckInterval, IdleCheckInterval)
                : null;
        }
    }

    /// <inheritdoc />
    public void EndSession(SessionEndReason reason)
    {
        UserSession? ended;
        lock (_sync)
        {
            ended = _current;
            _current = null;
            _idleTimer?.Dispose();
            _idleTimer = null;
        }

        if (ended is not null)
        {
            LogSessionEnded(ended.UserId, reason);
            SessionEnded?.Invoke(this, new SessionEndedEventArgs(ended, reason));
        }
    }

    /// <inheritdoc />
    public void RecordActivity()
    {
        lock (_sync)
        {
            if (_current is not null)
            {
                _lastActivityUtc = _timeProvider.GetUtcNow();
            }
        }
    }

    /// <summary>Revisa si se superó el tiempo de inactividad y, en ese caso, cierra la sesión. Lo llama el temporizador.</summary>
    /// <returns><c>true</c> si cerró la sesión.</returns>
    public bool CheckIdle()
    {
        bool expired;
        lock (_sync)
        {
            expired = _current is not null
                && _idleTimeout > TimeSpan.Zero
                && _timeProvider.GetUtcNow() - _lastActivityUtc >= _idleTimeout;
        }

        if (expired)
        {
            EndSession(SessionEndReason.IdleTimeout);
        }

        return expired;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            _idleTimer?.Dispose();
            _idleTimer = null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sesión del usuario {UserId} terminada: {Reason}.")]
    private partial void LogSessionEnded(Guid userId, SessionEndReason reason);
}
