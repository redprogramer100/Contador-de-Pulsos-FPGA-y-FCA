namespace ElectronicaLab.Application.PasswordReset;

/// <summary>Confirmación de restablecimiento con el código recibido por correo.</summary>
/// <param name="Email">Correo al que se envió el código.</param>
/// <param name="Code">Código de 8 dígitos.</param>
/// <param name="NewPassword">Nueva contraseña.</param>
/// <param name="ConfirmPassword">Repetición.</param>
public sealed record EmailCodeResetRequest(string Email, string Code, string NewPassword, string ConfirmPassword)
{
    /// <summary>Oculta secretos si se imprime.</summary>
    /// <returns>Representación sin secretos.</returns>
    public override string ToString() => "EmailCodeResetRequest { *** }";
}

/// <summary>Restablecimiento sin internet con un código de recuperación.</summary>
/// <param name="UserName">Usuario.</param>
/// <param name="RecoveryCode">Código <c>XXXX-XXXX-XXXX-XXXX</c> (se aceptan sin guiones y en minúsculas).</param>
/// <param name="NewPassword">Nueva contraseña.</param>
/// <param name="ConfirmPassword">Repetición.</param>
public sealed record RecoveryCodeResetRequest(string UserName, string RecoveryCode, string NewPassword, string ConfirmPassword)
{
    /// <summary>Oculta secretos si se imprime.</summary>
    /// <returns>Representación sin secretos.</returns>
    public override string ToString() => "RecoveryCodeResetRequest { *** }";
}

/// <summary>Resultado de confirmar un restablecimiento.</summary>
public enum PasswordResetStatus
{
    /// <summary>Contraseña cambiada. La UI vuelve al Login.</summary>
    Success,

    /// <summary>Código inválido, caducado, ya usado, agotado o cuenta inexistente. Mensaje único y genérico.</summary>
    InvalidOrExpiredCode,

    /// <summary>La nueva contraseña no cumple la política (ver errores). Solo se evalúa DESPUÉS de validar el código.</summary>
    PasswordRejected,

    /// <summary>Demasiados intentos desde este equipo; esperar.</summary>
    TooManyAttempts,
}

/// <summary>Respuesta de confirmación.</summary>
/// <param name="Status">Estado.</param>
/// <param name="Errors">Errores de política en español.</param>
/// <param name="RemainingRecoveryCodes">Códigos de recuperación restantes tras usar uno (para avisar si quedan pocos).</param>
public sealed record PasswordResetResult(PasswordResetStatus Status, IReadOnlyList<string> Errors, int? RemainingRecoveryCodes = null);

/// <summary>
/// Restablecimiento de contraseña. Ver ADR 0003. Reglas clave:
/// <list type="bullet">
/// <item>Código de 8 dígitos con <c>RandomNumberGenerator</c>, guardado como HMAC, caduca en 15 min, un solo uso, 5 intentos máx.</item>
/// <item>Emitir un código nuevo invalida los anteriores. Máx. 3 envíos/hora por cuenta y 60 s entre envíos.</item>
/// <item><see cref="RequestEmailCodeAsync"/> tarda lo mismo y responde igual exista o no el correo (el envío real va en segundo plano).</item>
/// <item>Al completar: nuevo hash, desbloqueo, invalidar códigos, renovar SecurityStamp, auditar y enviar aviso por correo.</item>
/// </list>
/// </summary>
public interface IPasswordResetService
{
    /// <summary>Solicita un código por correo. No devuelve nada a propósito: la UI muestra siempre
    /// "Si el correo está registrado, recibirás un código en unos minutos".</summary>
    /// <param name="email">Correo escrito.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task RequestEmailCodeAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>Confirma con el código del correo y fija la nueva contraseña.</summary>
    /// <param name="request">Datos.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<PasswordResetResult> ResetWithEmailCodeAsync(EmailCodeResetRequest request, CancellationToken cancellationToken = default);

    /// <summary>Confirma con un código de recuperación (sin internet) y fija la nueva contraseña.</summary>
    /// <param name="request">Datos.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<PasswordResetResult> ResetWithRecoveryCodeAsync(RecoveryCodeResetRequest request, CancellationToken cancellationToken = default);

    /// <summary>Indica si el envío por correo está disponible (SMTP configurado). Si no, la UI ofrece solo el código de recuperación.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task<bool> IsEmailResetAvailableAsync(CancellationToken cancellationToken = default);
}
