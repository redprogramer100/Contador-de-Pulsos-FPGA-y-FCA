using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Authentication;

/// <summary>Datos del formulario de inicio de sesión.</summary>
/// <param name="UserName">Usuario escrito.</param>
/// <param name="Password">Contraseña escrita (se obtiene de <c>PasswordBox</c>; no se guarda ni se registra).</param>
public sealed record LoginRequest(string UserName, string Password)
{
    /// <summary>Oculta la contraseña si el record se imprime o se registra por error.</summary>
    /// <returns>Representación sin contraseña.</returns>
    /// <remarks>El usuario también se oculta: el campo puede contener una contraseña tecleada por error (QA-020).</remarks>
    public override string ToString() => "LoginRequest { UserName = ***, Password = *** }";
}

/// <summary>Resultado del inicio de sesión.</summary>
public enum LoginStatus
{
    /// <summary>Correcto; la sesión ya está iniciada en <see cref="Session.ISessionService"/>.</summary>
    Success,

    /// <summary>Correcto, pero debe cambiar la contraseña antes de continuar (no se pasa a la pantalla de carga).</summary>
    PasswordChangeRequired,

    /// <summary>Usuario inexistente, contraseña incorrecta o cuenta desactivada. La UI muestra SIEMPRE "Usuario o contraseña incorrectos".</summary>
    InvalidCredentials,

    /// <summary>
    /// Demasiados intentos. Se aplica igual a usuarios inexistentes (contador en memoria por nombre normalizado),
    /// por lo que no revela si la cuenta existe.
    /// </summary>
    TemporarilyLocked,
}

/// <summary>Respuesta de <see cref="IAuthenticationService.LoginAsync"/>.</summary>
/// <param name="Status">Resultado.</param>
/// <param name="RetryAfter">Tiempo restante de bloqueo si <see cref="LoginStatus.TemporarilyLocked"/>.</param>
public sealed record LoginResult(LoginStatus Status, TimeSpan? RetryAfter = null);

/// <summary>
/// Caso de uso de autenticación. Reglas: normalizar usuario; si no existe, <see cref="Security.IPasswordHasher.VerifyDummy"/>;
/// bloqueo progresivo según <see cref="Options.SecurityOptions"/>; rehash si hace falta; auditar todo; iniciar la sesión.
/// </summary>
public interface IAuthenticationService
{
    /// <summary>Intenta iniciar sesión.</summary>
    /// <param name="request">Credenciales.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default);

    /// <summary>Cierra la sesión actual (manual o por inactividad) y la audita.</summary>
    /// <param name="reason">Motivo.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task LogoutAsync(Session.SessionEndReason reason, CancellationToken cancellationToken = default);
}

/// <summary>Información pública del usuario autenticado (sin hash ni datos sensibles).</summary>
/// <param name="UserId">Id.</param>
/// <param name="UserName">Nombre para mostrar.</param>
/// <param name="Email">Correo.</param>
/// <param name="Role">Rol.</param>
/// <param name="StartedUtc">Inicio de la sesión.</param>
public sealed record UserSession(Guid UserId, string UserName, string Email, UserRole Role, DateTimeOffset StartedUtc);
