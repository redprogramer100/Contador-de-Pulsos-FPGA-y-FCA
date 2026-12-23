using ElectronicaLab.Application.Options;

namespace ElectronicaLab.Application.Authentication;

/// <summary>
/// Contador de intentos en memoria para nombres de usuario que NO existen. Aplica exactamente el mismo bloqueo que a una
/// cuenta real para que el comportamiento no revele si la cuenta existe (ADR 0002). No se persiste a propósito.
/// </summary>
public sealed class UnknownUserLockoutTracker
{
    /// <summary>Máximo de nombres distintos recordados (evita crecer sin límite si alguien prueba miles de nombres).</summary>
    public const int MaxTrackedNames = 1000;

    private readonly object _sync = new();
    private readonly Dictionary<string, LockoutState> _states = new(StringComparer.Ordinal);

    /// <summary>Estado actual del nombre normalizado.</summary>
    /// <param name="normalizedUserName">Nombre normalizado.</param>
    /// <returns>Estado (vacío si no hay registros).</returns>
    public LockoutState Get(string normalizedUserName)
    {
        lock (_sync)
        {
            return _states.TryGetValue(normalizedUserName, out LockoutState state) ? state : default;
        }
    }

    /// <summary>Registra un fallo para el nombre normalizado.</summary>
    /// <param name="normalizedUserName">Nombre normalizado.</param>
    /// <param name="nowUtc">Hora actual.</param>
    /// <param name="options">Opciones.</param>
    /// <returns>Nuevo estado y si quedó bloqueado con este fallo.</returns>
    public (LockoutState State, bool LockedNow) RegisterFailure(string normalizedUserName, DateTimeOffset nowUtc, SecurityOptions options)
    {
        lock (_sync)
        {
            if (!_states.TryGetValue(normalizedUserName, out LockoutState current) && _states.Count >= MaxTrackedNames)
            {
                PurgeInactive(nowUtc);
                if (_states.Count >= MaxTrackedNames)
                {
                    _states.Remove(_states.Keys.First());
                }
            }

            (LockoutState next, bool lockedNow) = LockoutPolicy.RegisterFailure(current, nowUtc, options);
            _states[normalizedUserName] = next;
            return (next, lockedNow);
        }
    }

    private void PurgeInactive(DateTimeOffset nowUtc)
    {
        List<string> inactive = _states
            .Where(pair => !pair.Value.IsLockedAt(nowUtc) && pair.Value.FailedCount == 0)
            .Select(pair => pair.Key)
            .ToList();
        foreach (string key in inactive)
        {
            _states.Remove(key);
        }
    }
}
