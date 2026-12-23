namespace ElectronicaLab.Domain.Auditing;

/// <summary>
/// Registro de auditoría, solo inserción. Encadenado con HMAC (cada entrada incluye el hash de la anterior)
/// para detectar borrados o modificaciones. NUNCA guarda contraseñas, códigos ni hashes de credenciales.
/// </summary>
public sealed class AuditEntry
{
    /// <summary>Secuencia autoincremental; define el orden de la cadena.</summary>
    public long Id { get; set; }

    /// <summary>Momento del evento (UTC).</summary>
    public DateTimeOffset TimestampUtc { get; set; }

    /// <summary>Tipo de evento.</summary>
    public AuditEventType EventType { get; set; }

    /// <summary>Usuario afectado, si se conoce.</summary>
    public Guid? UserId { get; set; }

    /// <summary>Nombre de usuario afectado (solo si existe; nunca el texto libre de un intento con usuario inexistente).</summary>
    public string? UserName { get; set; }

    /// <summary>Usuario que ejecutó la acción si es distinto del afectado (p. ej. el admin que fuerza un reset).</summary>
    public Guid? ActorUserId { get; set; }

    /// <summary>Detalle corto no sensible (p. ej. "método=correo", "bloqueo=5 min").</summary>
    public string? Detail { get; set; }

    /// <summary>Nombre del equipo Windows donde ocurrió.</summary>
    public string MachineName { get; set; } = string.Empty;

    /// <summary>Hash de la entrada anterior (Base64); vacío en la primera.</summary>
    public string PreviousHash { get; set; } = string.Empty;

    /// <summary>HMAC-SHA256 (Base64) de los campos de esta entrada + <see cref="PreviousHash"/>.</summary>
    public string Hash { get; set; } = string.Empty;
}
