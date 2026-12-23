using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;

namespace ElectronicaLab.Application.Authentication;

/// <summary>Resultado de volver a pedir la contraseña dentro de una sesión.</summary>
public enum ReauthenticationStatus
{
    /// <summary>La contraseña es correcta.</summary>
    Verified,

    /// <summary>La contraseña no es correcta (el fallo ya se contó para el bloqueo y se auditó).</summary>
    WrongPassword,

    /// <summary>La cuenta está bloqueada (o este fallo la bloqueó): la sesión se cerró.</summary>
    LockedOut,
}

/// <summary>
/// Verifica la contraseña del usuario que tiene la sesión iniciada (PBKDF2, <see cref="IPasswordHasher"/>). Un fallo cuenta
/// para el bloqueo progresivo de la cuenta igual que en el inicio de sesión (<see cref="AccountFailureRecorder"/>), se
/// audita como <see cref="AuditEventType.ReauthenticationFailed"/> y, si bloquea la cuenta, cierra la sesión (QA-004).
/// Lo usan el cambio de contraseña, la regeneración de códigos y la firma electrónica. Nunca registra la contraseña.
/// </summary>
public sealed class CurrentUserReauthenticator
{
    private readonly IPasswordHasher _passwordHasher;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly TimeProvider _timeProvider;
    private readonly AccountFailureRecorder _failureRecorder;

    /// <summary>Crea el verificador.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo (contadores de fallos).</param>
    /// <param name="passwordHasher">Hasher PBKDF2.</param>
    /// <param name="sessionService">Sesión actual (se cierra si la cuenta queda bloqueada).</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="securityOptions">Opciones de bloqueo progresivo.</param>
    public CurrentUserReauthenticator(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ISessionService sessionService,
        IAuditLog auditLog,
        TimeProvider timeProvider,
        SecurityOptions securityOptions)
    {
        ArgumentNullException.ThrowIfNull(securityOptions);
        _passwordHasher = passwordHasher;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _timeProvider = timeProvider;
        _failureRecorder = new AccountFailureRecorder(unitOfWorkFactory, securityOptions);
    }

    /// <summary>
    /// Tras una verificación correcta, pone a cero los fallos consecutivos de <paramref name="user"/> (sin tocar el nivel de
    /// bloqueo), igual que el inicio de sesión. Solo cambia la entidad: la guarda quien la cargó, con su unidad de trabajo
    /// (el contador es token de concurrencia, así que no se escribe desde otra unidad de trabajo).
    /// </summary>
    /// <param name="user">Usuario verificado.</param>
    /// <returns><c>true</c> si había fallos que poner a cero (hay que guardar).</returns>
    public static bool ResetFailedAttempts(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (user.FailedLoginCount == 0)
        {
            return false;
        }

        user.FailedLoginCount = 0;
        return true;
    }

    /// <summary>Comprueba la contraseña de <paramref name="user"/>.</summary>
    /// <param name="user">Usuario de la sesión, leído de la BD.</param>
    /// <param name="password">Contraseña escrita (no se guarda ni se registra).</param>
    /// <param name="operation">Operación para el detalle de auditoría (sin datos sensibles, p. ej. <c>operacion=firma</c>).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Resultado.</returns>
    public async Task<ReauthenticationStatus> VerifyAsync(User user, string password, string operation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (user.LockoutEndUtc is { } lockoutEnd && lockoutEnd > now)
        {
            _sessionService.EndSession(SessionEndReason.SecurityChange);
            return ReauthenticationStatus.LockedOut;
        }

        PasswordVerificationResult verification = await Task.Run(() => _passwordHasher.Verify(user.PasswordHash, password ?? string.Empty), cancellationToken).ConfigureAwait(false);
        if (verification != PasswordVerificationResult.Failed)
        {
            return ReauthenticationStatus.Verified;
        }

        (_, bool lockedNow) = await _failureRecorder.RegisterAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.ReauthenticationFailed, user.Id, user.UserName, Detail: operation), cancellationToken).ConfigureAwait(false);
        if (!lockedNow)
        {
            return ReauthenticationStatus.WrongPassword;
        }

        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.AccountLocked, user.Id, user.UserName, Detail: "motivo=reautenticacion"), cancellationToken).ConfigureAwait(false);
        _sessionService.EndSession(SessionEndReason.SecurityChange);
        return ReauthenticationStatus.LockedOut;
    }
}
