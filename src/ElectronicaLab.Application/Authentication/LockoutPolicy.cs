using ElectronicaLab.Application.Options;

namespace ElectronicaLab.Application.Authentication;

/// <summary>Estado de bloqueo de una cuenta o de un nombre inexistente (mismo algoritmo para ambos).</summary>
/// <param name="FailedCount">Fallos consecutivos desde el último bloqueo o acceso correcto.</param>
/// <param name="Level">Bloqueos consecutivos (determina la duración del siguiente).</param>
/// <param name="LockoutEndUtc">Fin del bloqueo actual, si lo hay.</param>
public readonly record struct LockoutState(int FailedCount, int Level, DateTimeOffset? LockoutEndUtc)
{
    /// <summary>Indica si está bloqueado en el instante indicado.</summary>
    /// <param name="nowUtc">Hora actual.</param>
    /// <returns><c>true</c> si sigue bloqueado.</returns>
    public bool IsLockedAt(DateTimeOffset nowUtc) => LockoutEndUtc is { } end && end > nowUtc;
}

/// <summary>
/// Bloqueo progresivo (ADR 0002): tras <see cref="SecurityOptions.MaxFailedLoginAttempts"/> fallos se bloquea
/// <see cref="SecurityOptions.LockoutBaseMinutes"/>; cada bloqueo consecutivo duplica la duración hasta
/// <see cref="SecurityOptions.LockoutMaxMinutes"/>. Un acceso correcto lo reinicia todo.
/// </summary>
public static class LockoutPolicy
{
    /// <summary>Exponente máximo para evitar desbordes al duplicar.</summary>
    private const int MaxDoublingExponent = 20;

    /// <summary>Registra un fallo y calcula el nuevo estado.</summary>
    /// <param name="state">Estado actual.</param>
    /// <param name="nowUtc">Hora actual.</param>
    /// <param name="options">Opciones de seguridad.</param>
    /// <returns>Nuevo estado y si este fallo provocó un bloqueo.</returns>
    public static (LockoutState State, bool LockedNow) RegisterFailure(LockoutState state, DateTimeOffset nowUtc, SecurityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int failed = state.FailedCount + 1;
        if (failed < options.MaxFailedLoginAttempts)
        {
            return (state with { FailedCount = failed }, false);
        }

        TimeSpan duration = CalculateDuration(state.Level, options);
        return (new LockoutState(0, state.Level + 1, nowUtc + duration), true);
    }

    /// <summary>Duración del bloqueo para un nivel dado.</summary>
    /// <param name="level">Bloqueos consecutivos previos (0 = primer bloqueo).</param>
    /// <param name="options">Opciones.</param>
    /// <returns>Duración, limitada al máximo configurado.</returns>
    public static TimeSpan CalculateDuration(int level, SecurityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        int exponent = Math.Clamp(level, 0, MaxDoublingExponent);
        double minutes = Math.Min(options.LockoutBaseMinutes * Math.Pow(2, exponent), options.LockoutMaxMinutes);
        return TimeSpan.FromMinutes(minutes);
    }
}
