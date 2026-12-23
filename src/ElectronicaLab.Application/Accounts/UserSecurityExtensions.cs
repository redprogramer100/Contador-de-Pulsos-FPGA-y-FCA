using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Accounts;

/// <summary>Operaciones de seguridad comunes sobre <see cref="User"/>, para aplicarlas siempre igual.</summary>
public static class UserSecurityExtensions
{
    /// <summary>
    /// Fija un nuevo hash de contraseña: desbloquea, reinicia contadores, renueva el <see cref="User.SecurityStamp"/>
    /// y registra la fecha del cambio.
    /// </summary>
    /// <param name="user">Usuario.</param>
    /// <param name="passwordHash">Hash nuevo (ya calculado).</param>
    /// <param name="nowUtc">Hora actual.</param>
    /// <param name="mustChangePassword"><c>true</c> si es una contraseña temporal que debe cambiarse al entrar.</param>
    public static void ApplyNewPassword(this User user, string passwordHash, DateTimeOffset nowUtc, bool mustChangePassword = false)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentException.ThrowIfNullOrWhiteSpace(passwordHash);
        user.PasswordHash = passwordHash;
        user.MustChangePassword = mustChangePassword;
        user.FailedLoginCount = 0;
        user.LockoutLevel = 0;
        user.LockoutEndUtc = null;
        user.PasswordChangedUtc = nowUtc;
        user.SecurityStamp = Guid.NewGuid();
    }
}
