namespace ElectronicaLab.Application.Options;

/// <summary>
/// Mínimos de seguridad fijados en el código (QA-006): aunque la configuración diga otra cosa, nunca se desactiva el
/// cierre por inactividad ni se relaja el bloqueo por debajo de estos valores.
/// </summary>
public static class SecurityBaseline
{
    /// <summary>Inactividad máxima admitida antes de cerrar la sesión [min] (0 = desactivado no se permite).</summary>
    public const int MinSessionIdleTimeoutMinutes = 1;

    /// <summary>Máximo de intentos fallidos antes de bloquear.</summary>
    public const int MaxFailedLoginAttemptsCeiling = 10;

    /// <summary>Duración máxima mínima de un bloqueo [min].</summary>
    public const int MinLockoutMaxMinutes = 15;

    /// <summary>Iteraciones PBKDF2 mínimas (OWASP).</summary>
    public const int MinPbkdf2Iterations = 600_000;

    /// <summary>Longitud mínima de contraseña (NIST).</summary>
    public const int MinPasswordLength = 10;

    /// <summary>Corrige en el sitio los valores que queden por debajo de los mínimos.</summary>
    /// <param name="options">Opciones enlazadas desde la configuración.</param>
    public static void Enforce(SecurityOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.SessionIdleTimeoutMinutes = Math.Max(options.SessionIdleTimeoutMinutes, MinSessionIdleTimeoutMinutes);
        options.MaxFailedLoginAttempts = Math.Min(options.MaxFailedLoginAttempts, MaxFailedLoginAttemptsCeiling);
        options.LockoutMaxMinutes = Math.Max(options.LockoutMaxMinutes, MinLockoutMaxMinutes);
        options.Pbkdf2Iterations = Math.Max(options.Pbkdf2Iterations, MinPbkdf2Iterations);
        options.MinPasswordLength = Math.Max(options.MinPasswordLength, MinPasswordLength);
    }
}
