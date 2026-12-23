namespace ElectronicaLab.Domain.Identity;

/// <summary>
/// Código de restablecimiento enviado por correo. Solo se guarda su HMAC, nunca el código.
/// Un solo uso, caducidad corta y número máximo de intentos. Ver ADR 0003.
/// </summary>
public sealed class PasswordResetCode
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Usuario al que pertenece.</summary>
    public Guid UserId { get; set; }

    /// <summary>HMAC-SHA256 (Base64) del código con la clave secreta de la instalación.</summary>
    public string CodeHash { get; set; } = string.Empty;

    /// <summary>Momento de emisión (UTC). También sirve para limitar la frecuencia de envíos.</summary>
    public DateTimeOffset CreatedUtc { get; set; }

    /// <summary>Caducidad (UTC).</summary>
    public DateTimeOffset ExpiresUtc { get; set; }

    /// <summary>Intentos de verificación fallidos con este código.</summary>
    public int FailedAttempts { get; set; }

    /// <summary>Momento en que se usó o se invalidó (UTC); <c>null</c> si sigue vigente.</summary>
    public DateTimeOffset? ConsumedUtc { get; set; }
}
