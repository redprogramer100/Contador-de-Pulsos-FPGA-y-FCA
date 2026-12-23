namespace ElectronicaLab.Domain.Identity;

/// <summary>
/// Intentos fallidos de inicio de sesión con un nombre de usuario que NO existe. Se persiste para que, tras reiniciar la app,
/// un nombre inexistente siga bloqueado igual que una cuenta real (no permite enumerar cuentas). Solo guarda un HMAC del
/// nombre normalizado, nunca el texto escrito (podría ser una contraseña tecleada en el campo equivocado).
/// </summary>
public sealed class LoginThrottle
{
    /// <summary>HMAC (Base64) del nombre normalizado con la clave de integridad de la instalación. Clave primaria.</summary>
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>Fallos consecutivos desde el último bloqueo.</summary>
    public int FailedCount { get; set; }

    /// <summary>Bloqueos consecutivos (duración progresiva).</summary>
    public int LockoutLevel { get; set; }

    /// <summary>Fin del bloqueo (UTC), si lo hay.</summary>
    public DateTimeOffset? LockoutEndUtc { get; set; }

    /// <summary>Último fallo (UTC); sirve para purgar entradas antiguas.</summary>
    public DateTimeOffset LastFailureUtc { get; set; }
}
