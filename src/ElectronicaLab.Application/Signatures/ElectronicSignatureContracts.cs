namespace ElectronicaLab.Application.Signatures;

/// <summary>
/// Firma electrónica de una operación: el usuario que tiene la sesión iniciada repitió su contraseña justo antes de
/// confirmarla (estilo FDA 21 CFR Part 11: quién, cuándo, qué significa la firma y por qué). No contiene la contraseña.
/// </summary>
/// <param name="UserId">Usuario que firmó (el de la sesión).</param>
/// <param name="UserName">Nombre del usuario que firmó.</param>
/// <param name="SignedUtc">Momento de la firma.</param>
/// <param name="Meaning">Qué se firma (p. ej. «Guardar la biblioteca de instrumentos»).</param>
/// <param name="Reason">Motivo del cambio escrito por el usuario, o <c>null</c> si no lo indicó.</param>
/// <remarks>
/// Es de un solo uso y está ligada a la operación (QA2-013): <see cref="IElectronicSignatureService"/> la anota en
/// <see cref="ElectronicSignatureLedger"/> con un <see cref="Id"/> único, y quien la usa la consume comprobando su
/// <see cref="Meaning"/>. Una firma construida a mano (sin pasar por el servicio) no se acepta.
/// </remarks>
public sealed record ElectronicSignature(Guid UserId, string UserName, DateTimeOffset SignedUtc, string Meaning, string? Reason)
{
    /// <summary>Identificador de un solo uso que asigna <see cref="ElectronicSignatureLedger.Issue"/> (vacío si no se emitió).</summary>
    public Guid Id { get; init; }
}

/// <summary>Resultado de pedir una firma.</summary>
public enum ElectronicSignatureStatus
{
    /// <summary>Contraseña correcta: firma emitida.</summary>
    Accepted,

    /// <summary>Contraseña vacía o incorrecta (si era incorrecta, cuenta para el bloqueo).</summary>
    WrongPassword,

    /// <summary>La cuenta está bloqueada por demasiados intentos: la sesión se cerró.</summary>
    LockedOut,

    /// <summary>No hay sesión iniciada (o el usuario ya no está activo).</summary>
    SessionEnded,

    /// <summary>El motivo es demasiado largo.</summary>
    InvalidReason,
}

/// <summary>Respuesta de <see cref="IElectronicSignatureService.SignAsync"/>.</summary>
/// <param name="Status">Qué pasó.</param>
/// <param name="Signature">Firma (solo si <see cref="ElectronicSignatureStatus.Accepted"/>).</param>
/// <param name="ErrorMessage">Mensaje para el usuario si no se firmó.</param>
public sealed record ElectronicSignatureResult(ElectronicSignatureStatus Status, ElectronicSignature? Signature, string? ErrorMessage)
{
    /// <summary><c>true</c> si se emitió la firma.</summary>
    public bool Succeeded => Status == ElectronicSignatureStatus.Accepted && Signature is not null;
}

/// <summary>
/// Firma electrónica con la contraseña del usuario de la sesión. Reutiliza la verificación PBKDF2 y el bloqueo progresivo
/// de la cuenta (<see cref="Authentication.CurrentUserReauthenticator"/>); los fallos se auditan como
/// <c>ReauthenticationFailed</c>. La firma en sí se audita junto con la operación firmada (lo hace quien la usa).
/// </summary>
public interface IElectronicSignatureService
{
    /// <summary>Verifica la contraseña del usuario de la sesión y, si es correcta, emite la firma.</summary>
    /// <param name="password">Contraseña escrita (se usa y se descarta; nunca se registra).</param>
    /// <param name="meaning">Qué se firma, en lenguaje del usuario.</param>
    /// <param name="reason">Motivo opcional (máx. <see cref="ElectronicSignatureRules.MaxReasonLength"/> caracteres).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<ElectronicSignatureResult> SignAsync(string password, string meaning, string? reason, CancellationToken cancellationToken = default);
}

/// <summary>Reglas comunes de la firma electrónica.</summary>
public static class ElectronicSignatureRules
{
    /// <summary>Longitud máxima del motivo (cabe en el detalle de auditoría junto con la operación).</summary>
    public const int MaxReasonLength = 160;

    /// <summary>Tiempo máximo entre la firma y la operación firmada.</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Limpia el motivo: quita espacios sobrantes y saltos de línea (el detalle de auditoría es de una línea). Vacío pasa
    /// a <c>null</c>.
    /// </summary>
    /// <param name="reason">Motivo escrito.</param>
    /// <returns>Motivo limpio o <c>null</c>.</returns>
    public static string? NormalizeReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        string singleLine = string.Join(' ', reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return singleLine.Length == 0 ? null : singleLine;
    }
}
