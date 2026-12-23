using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Accounts;

/// <summary>Datos del asistente de primer arranque o del alta de un usuario.</summary>
/// <param name="UserName">Usuario (3–32 caracteres: letras, dígitos, punto, guion, guion bajo).</param>
/// <param name="Email">Correo válido y único.</param>
/// <param name="Password">Contraseña (validada con <see cref="IPasswordPolicy"/>).</param>
/// <param name="ConfirmPassword">Repetición (se valida igualdad).</param>
public sealed record CreateAccountRequest(string UserName, string Email, string Password, string ConfirmPassword)
{
    /// <summary>Oculta contraseñas si se imprime.</summary>
    /// <returns>Representación sin contraseñas.</returns>
    public override string ToString() => $"CreateAccountRequest {{ UserName = {UserName}, Email = {Email}, Password = *** }}";
}

/// <summary>Estado de un alta de cuenta.</summary>
public enum AccountCreationStatus
{
    /// <summary>Creada.</summary>
    Success,

    /// <summary>Datos inválidos (ver <see cref="AccountCreationResult.Errors"/>).</summary>
    ValidationFailed,

    /// <summary>El usuario o el correo ya existen (solo se informa a un administrador o en el asistente).</summary>
    Duplicate,

    /// <summary>Se intentó el asistente de primer arranque pero ya existe un administrador.</summary>
    SetupAlreadyCompleted,
}

/// <summary>Resultado del alta.</summary>
/// <param name="Status">Estado.</param>
/// <param name="Errors">Errores de validación en español.</param>
/// <param name="RecoveryCodes">Códigos de recuperación en claro: se muestran UNA sola vez y luego se descartan de memoria.</param>
public sealed record AccountCreationResult(AccountCreationStatus Status, IReadOnlyList<string> Errors, IReadOnlyList<string> RecoveryCodes);

/// <summary>Asistente de primer arranque: no hay credenciales por defecto.</summary>
public interface IFirstRunSetupService
{
    /// <summary><c>true</c> solo en una instalación nueva: sin ningún usuario y sin claves de instalación (ADR 0007).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<bool> IsSetupRequiredAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Crea el primer administrador, genera las claves HMAC de la instalación y los códigos de recuperación.
    /// Debe volver a comprobar dentro de la transacción que no existe administrador (evita una segunda ejecución).
    /// </summary>
    /// <param name="request">Datos.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<AccountCreationResult> CreateInitialAdministratorAsync(CreateAccountRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Datos para cambiar la contraseña propia.</summary>
/// <param name="CurrentPassword">Contraseña actual (o temporal).</param>
/// <param name="NewPassword">Nueva.</param>
/// <param name="ConfirmPassword">Repetición.</param>
public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword, string ConfirmPassword)
{
    /// <summary>Oculta contraseñas si se imprime.</summary>
    /// <returns>Representación sin contraseñas.</returns>
    public override string ToString() => "ChangePasswordRequest { *** }";
}

/// <summary>Resultado de una operación de contraseña.</summary>
/// <param name="Succeeded">Éxito.</param>
/// <param name="Errors">Errores en español (política, contraseña actual incorrecta, etc.).</param>
public sealed record PasswordOperationResult(bool Succeeded, IReadOnlyList<string> Errors);

/// <summary>Operaciones del usuario autenticado sobre su propia cuenta.</summary>
public interface IAccountService
{
    /// <summary>
    /// Cambia la contraseña del usuario actual, invalida códigos de restablecimiento vigentes, renueva el SecurityStamp,
    /// audita y envía un correo de aviso "tu contraseña cambió" (si hay SMTP configurado; el fallo de envío no revierte el cambio).
    /// </summary>
    /// <param name="request">Datos.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<PasswordOperationResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default);

    /// <summary>Regenera los códigos de recuperación (invalida los anteriores). Requiere la contraseña actual.</summary>
    /// <param name="currentPassword">Contraseña actual.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Códigos nuevos en claro (mostrar una vez) o lista vacía si la contraseña es incorrecta.</returns>
    Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(string currentPassword, CancellationToken cancellationToken = default);
}

/// <summary>Resumen de usuario para la lista de administración (sin datos sensibles).</summary>
/// <param name="Id">Id.</param>
/// <param name="UserName">Usuario.</param>
/// <param name="Email">Correo.</param>
/// <param name="Role">Rol.</param>
/// <param name="IsActive">Activo.</param>
/// <param name="IsLockedOut">Bloqueado en este momento.</param>
/// <param name="LastLoginUtc">Último acceso.</param>
public sealed record UserSummary(Guid Id, string UserName, string Email, UserRole Role, bool IsActive, bool IsLockedOut, DateTimeOffset? LastLoginUtc);

/// <summary>
/// Administración de usuarios. TODAS las operaciones verifican que la sesión actual sea <see cref="UserRole.Administrator"/>
/// (lanzan <see cref="UnauthorizedAccessException"/> si no) y se auditan con el actor.
/// </summary>
public interface IUserAdministrationService
{
    /// <summary>Lista usuarios.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<IReadOnlyList<UserSummary>> ListUsersAsync(CancellationToken cancellationToken = default);

    /// <summary>Crea un usuario con rol indicado.</summary>
    /// <param name="request">Datos.</param>
    /// <param name="role">Rol.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<AccountCreationResult> CreateUserAsync(CreateAccountRequest request, UserRole role, CancellationToken cancellationToken = default);

    /// <summary>Activa o desactiva una cuenta. No permite desactivar al último administrador activo ni a uno mismo.</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="isActive">Nuevo estado.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<PasswordOperationResult> SetActiveAsync(Guid userId, bool isActive, CancellationToken cancellationToken = default);

    /// <summary>
    /// Fuerza el restablecimiento: genera una contraseña temporal, marca <c>MustChangePassword</c>, desbloquea la cuenta
    /// e invalida códigos vigentes. La contraseña temporal se muestra UNA vez al admin para entregarla en persona.
    /// </summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Contraseña temporal en claro.</returns>
    Task<string> ForcePasswordResetAsync(Guid userId, CancellationToken cancellationToken = default);
}
