using System.Globalization;
using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>Campos de <see cref="User"/> protegidos por <see cref="User.IntegrityMac"/> (QA-001).</summary>
public static class UserIntegrity
{
    /// <summary>Propósito del MAC de usuarios.</summary>
    public const string Purpose = "user-v1";

    /// <summary>Campos canónicos: identidad, hash, rol, estado, cambio obligatorio y sello de seguridad.</summary>
    /// <param name="user">Usuario.</param>
    /// <returns>Campos en orden.</returns>
    /// <remarks>
    /// Los contadores de bloqueo no forman parte: cambian en cada fallo y su manipulación solo afecta a la propia cuenta.
    /// </remarks>
    public static IEnumerable<string?> Fields(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        yield return user.Id.ToString("D");
        yield return user.NormalizedUserName;
        yield return user.NormalizedEmail;
        yield return user.PasswordHash;
        yield return user.Role.ToString();
        yield return user.IsActive.ToString(CultureInfo.InvariantCulture);
        yield return user.MustChangePassword.ToString(CultureInfo.InvariantCulture);
        yield return user.SecurityStamp.ToString("D");
    }
}
