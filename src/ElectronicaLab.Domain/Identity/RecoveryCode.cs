namespace ElectronicaLab.Domain.Identity;

/// <summary>
/// Código de recuperación sin internet (formato <c>XXXX-XXXX-XXXX-XXXX</c>, 80 bits de entropía).
/// Se muestra una sola vez al crear la cuenta o al regenerarlos; aquí solo su HMAC. Un solo uso.
/// </summary>
public sealed class RecoveryCode
{
    /// <summary>Identificador.</summary>
    public Guid Id { get; set; }

    /// <summary>Usuario al que pertenece.</summary>
    public Guid UserId { get; set; }

    /// <summary>HMAC-SHA256 (Base64) del código normalizado (sin guiones, mayúsculas).</summary>
    public string CodeHash { get; set; } = string.Empty;

    /// <summary>Fecha de generación (UTC).</summary>
    public DateTimeOffset CreatedUtc { get; set; }

    /// <summary>Fecha de uso (UTC); <c>null</c> si no se ha usado.</summary>
    public DateTimeOffset? UsedUtc { get; set; }
}
