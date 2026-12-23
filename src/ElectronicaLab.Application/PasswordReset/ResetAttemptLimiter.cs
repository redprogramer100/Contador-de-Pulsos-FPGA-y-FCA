namespace ElectronicaLab.Application.PasswordReset;

/// <summary>
/// Limita los intentos fallidos de confirmación de restablecimiento desde este equipo (ventana deslizante en memoria),
/// para frenar la prueba masiva de códigos aunque se cambie de cuenta o de correo.
/// </summary>
public sealed class ResetAttemptLimiter
{
    /// <summary>Fallos admitidos dentro de la ventana.</summary>
    public const int MaxFailuresPerWindow = 10;

    /// <summary>Duración de la ventana deslizante.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly object _sync = new();
    private readonly Queue<DateTimeOffset> _failures = new();
    private readonly TimeProvider _timeProvider;

    /// <summary>Crea el limitador.</summary>
    /// <param name="timeProvider">Reloj.</param>
    public ResetAttemptLimiter(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;
    }

    /// <summary>Indica si se alcanzó el máximo de fallos en la ventana actual.</summary>
    /// <returns><c>true</c> si hay que esperar.</returns>
    public bool IsLimited()
    {
        lock (_sync)
        {
            Trim(_timeProvider.GetUtcNow());
            return _failures.Count >= MaxFailuresPerWindow;
        }
    }

    /// <summary>Registra un intento fallido.</summary>
    public void RegisterFailure()
    {
        lock (_sync)
        {
            DateTimeOffset now = _timeProvider.GetUtcNow();
            Trim(now);
            _failures.Enqueue(now);
        }
    }

    private void Trim(DateTimeOffset now)
    {
        while (_failures.Count > 0 && now - _failures.Peek() >= Window)
        {
            _failures.Dequeue();
        }
    }
}
