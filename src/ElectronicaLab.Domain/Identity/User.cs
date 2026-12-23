namespace ElectronicaLab.Domain.Identity;

/// <summary>
/// Cuenta de usuario local. Entidad persistida por EF Core (configuración en Infrastructure,
/// nunca con atributos aquí). No contiene la contraseña: solo su hash PBKDF2 versionado.
/// </summary>
public sealed class User
{
    /// <summary>Identificador interno (GUID). No se muestra en la UI.</summary>
    public Guid Id { get; set; }

    /// <summary>Nombre de usuario tal como lo escribió el administrador (para mostrar).</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>Nombre normalizado (Trim + ToUpperInvariant). Índice único; se usa para buscar.</summary>
    public string NormalizedUserName { get; set; } = string.Empty;

    /// <summary>Correo para restablecimiento y avisos de seguridad.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Correo normalizado (Trim + ToUpperInvariant). Índice único.</summary>
    public string NormalizedEmail { get; set; } = string.Empty;

    /// <summary>Hash versionado: <c>PBKDF2-SHA256$v1$&lt;iteraciones&gt;$&lt;sal Base64&gt;$&lt;hash Base64&gt;</c>. Ver ADR 0002.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>Rol del usuario.</summary>
    public UserRole Role { get; set; }

    /// <summary>Si es <c>false</c> la cuenta no puede iniciar sesión (respuesta genérica de credenciales inválidas).</summary>
    public bool IsActive { get; set; } = true;

    /// <summary>Obliga a cambiar la contraseña en el próximo inicio de sesión (p. ej. tras un restablecimiento forzado por el admin).</summary>
    public bool MustChangePassword { get; set; }

    /// <summary>Intentos fallidos consecutivos desde el último inicio de sesión correcto.</summary>
    public int FailedLoginCount { get; set; }

    /// <summary>Número de bloqueos consecutivos; determina la duración del siguiente bloqueo (progresivo).</summary>
    public int LockoutLevel { get; set; }

    /// <summary>Fin del bloqueo temporal (UTC); <c>null</c> si no está bloqueada.</summary>
    public DateTimeOffset? LockoutEndUtc { get; set; }

    /// <summary>Fecha de creación (UTC).</summary>
    public DateTimeOffset CreatedUtc { get; set; }

    /// <summary>Último inicio de sesión correcto (UTC).</summary>
    public DateTimeOffset? LastLoginUtc { get; set; }

    /// <summary>Último cambio de contraseña (UTC).</summary>
    public DateTimeOffset PasswordChangedUtc { get; set; }

    /// <summary>Marca de concurrencia optimista (se regenera en cada cambio de seguridad).</summary>
    public Guid SecurityStamp { get; set; }

    /// <summary>
    /// HMAC (Base64) de las columnas de seguridad (rol, activo, hash, cambio obligatorio, sello…) con la clave de integridad
    /// de la instalación. Lo calcula y verifica Infrastructure; detecta cambios hechos fuera de la app (ADR 0007).
    /// </summary>
    public string IntegrityMac { get; set; } = string.Empty;
}
