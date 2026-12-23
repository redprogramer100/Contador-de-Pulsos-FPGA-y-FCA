using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Authentication;

/// <summary>
/// Inicio y cierre de sesión. Reglas (ADR 0002): mismo mensaje, mismo bloqueo y mismo coste de cálculo exista o no la cuenta;
/// bloqueo progresivo; rehash si los parámetros cambiaron; todo se audita sin datos sensibles.
/// </summary>
public sealed partial class AuthenticationService : IAuthenticationService
{
    /// <summary>
    /// Longitud máxima (unidades UTF-16) que se llega a pasar a PBKDF2: protege contra entradas enormes.
    /// Holgada respecto a los 128 caracteres de la política porque un emoji ocupa varias unidades.
    /// </summary>
    public const int MaxAcceptedPasswordLength = 512;

    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly TimeProvider _timeProvider;
    private readonly UnknownUserLockoutTracker _unknownUsers;
    private readonly SecurityOptions _options;
    private readonly ILogger<AuthenticationService> _logger;
    private readonly AccountFailureRecorder _failureRecorder;
    private Task _lastSessionAudit = Task.CompletedTask;

    /// <summary>Crea el servicio y se suscribe al fin de sesión para auditarlo.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo.</param>
    /// <param name="passwordHasher">Hasher de contraseñas.</param>
    /// <param name="sessionService">Sesión actual.</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="unknownUsers">Contador en memoria para nombres inexistentes.</param>
    /// <param name="options">Opciones de seguridad.</param>
    /// <param name="logger">Log técnico (sin datos sensibles).</param>
    public AuthenticationService(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ISessionService sessionService,
        IAuditLog auditLog,
        TimeProvider timeProvider,
        UnknownUserLockoutTracker unknownUsers,
        IOptions<SecurityOptions> options,
        ILogger<AuthenticationService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(sessionService);
        _unitOfWorkFactory = unitOfWorkFactory;
        _passwordHasher = passwordHasher;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _timeProvider = timeProvider;
        _unknownUsers = unknownUsers;
        _options = options.Value;
        _logger = logger;
        _failureRecorder = new AccountFailureRecorder(unitOfWorkFactory, _options);
        _sessionService.SessionEnded += OnSessionEnded;
    }

    /// <inheritdoc />
    public async Task<LoginResult> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string normalizedUserName = IdentityNormalizer.NormalizeUserName(request.UserName);
        string password = request.Password ?? string.Empty;
        DateTimeOffset now = _timeProvider.GetUtcNow();

        if (normalizedUserName.Length == 0 || password.Length == 0 || password.Length > MaxAcceptedPasswordLength)
        {
            await Task.Run(() => _passwordHasher.VerifyDummy(password), cancellationToken).ConfigureAwait(false);
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByUserNameAsync(normalizedUserName, cancellationToken).ConfigureAwait(false);

        return user is null
            ? await HandleUnknownUserAsync(unitOfWork, normalizedUserName, password, now, cancellationToken).ConfigureAwait(false)
            : await HandleExistingUserAsync(unitOfWork, user, password, now, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task LogoutAsync(SessionEndReason reason, CancellationToken cancellationToken = default)
    {
        // La auditoría del cierre se hace en OnSessionEnded (también cubre el cierre por inactividad). EndSession dispara
        // el evento de forma síncrona, así que aquí se espera a que esa escritura termine (importante al salir de la app).
        _sessionService.EndSession(reason);
        Task pending = Volatile.Read(ref _lastSessionAudit);
        await pending.ConfigureAwait(false);
    }

    private async Task<LoginResult> HandleUnknownUserAsync(
        IIdentityUnitOfWork unitOfWork, string normalizedUserName, string password, DateTimeOffset now, CancellationToken cancellationToken)
    {
        // El estado persistido hace que el bloqueo sobreviva a un reinicio igual que el de una cuenta real (QA-012).
        LoginThrottle? stored = await unitOfWork.LoginThrottles.FindAsync(normalizedUserName, cancellationToken).ConfigureAwait(false);
        LockoutState persisted = stored is null ? default : new LockoutState(stored.FailedCount, stored.LockoutLevel, stored.LockoutEndUtc);
        LockoutState state = Stronger(_unknownUsers.Get(normalizedUserName), persisted, now);
        if (state.IsLockedAt(now))
        {
            return Locked(state, now);
        }

        await Task.Run(() => _passwordHasher.VerifyDummy(password), cancellationToken).ConfigureAwait(false);
        (LockoutState next, bool lockedNow) = LockoutPolicy.RegisterFailure(state, now, _options);
        _unknownUsers.RegisterFailure(normalizedUserName, now, _options);
        LoginThrottle throttle = await unitOfWork.LoginThrottles.GetOrCreateAsync(normalizedUserName, now, cancellationToken).ConfigureAwait(false);
        throttle.FailedCount = next.FailedCount;
        throttle.LockoutLevel = next.Level;
        throttle.LockoutEndUtc = next.LockoutEndUtc;
        throttle.LastFailureUtc = now;
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        // El nombre escrito NO se audita: podría ser una contraseña tecleada en el campo equivocado.
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed, Detail: "motivo=credenciales"), cancellationToken).ConfigureAwait(false);
        return lockedNow ? Locked(next, now) : new LoginResult(LoginStatus.InvalidCredentials);
    }

    private async Task<LoginResult> HandleExistingUserAsync(IIdentityUnitOfWork unitOfWork, User user, string password, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var state = new LockoutState(user.FailedLoginCount, user.LockoutLevel, user.LockoutEndUtc);
        if (state.IsLockedAt(now))
        {
            return Locked(state, now);
        }

        PasswordVerificationResult verification = await Task.Run(() => _passwordHasher.Verify(user.PasswordHash, password), cancellationToken).ConfigureAwait(false);
        if (verification == PasswordVerificationResult.Failed || !user.IsActive)
        {
            return await RegisterUserFailureAsync(user, now, cancellationToken).ConfigureAwait(false);
        }

        if (verification == PasswordVerificationResult.SuccessRehashNeeded)
        {
            user.PasswordHash = await Task.Run(() => _passwordHasher.Hash(password), cancellationToken).ConfigureAwait(false);
            LogPasswordRehashed(user.Id);
        }

        user.FailedLoginCount = 0;
        user.LockoutLevel = 0;
        user.LockoutEndUtc = null;
        user.LastLoginUtc = now;
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        _sessionService.BeginSession(new UserSession(user.Id, user.UserName, user.Email, user.Role, now));
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.LoginSucceeded, user.Id, user.UserName), cancellationToken).ConfigureAwait(false);
        LogLoginSucceeded(user.Id, user.Role);

        return new LoginResult(user.MustChangePassword ? LoginStatus.PasswordChangeRequired : LoginStatus.Success);
    }

    private async Task<LoginResult> RegisterUserFailureAsync(User user, DateTimeOffset now, CancellationToken cancellationToken)
    {
        (LockoutState next, bool lockedNow) = await _failureRecorder.RegisterAsync(user.Id, now, cancellationToken).ConfigureAwait(false);

        string reason = user.IsActive ? "motivo=credenciales" : "motivo=cuenta-desactivada";
        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed, user.Id, user.UserName, Detail: reason), cancellationToken).ConfigureAwait(false);
        if (!lockedNow)
        {
            return new LoginResult(LoginStatus.InvalidCredentials);
        }

        TimeSpan duration = next.LockoutEndUtc!.Value - now;
        await _auditLog.WriteAsync(
            new AuditEvent(AuditEventType.AccountLocked, user.Id, user.UserName, Detail: FormattableString.Invariant($"bloqueo={duration.TotalMinutes:0} min")),
            cancellationToken).ConfigureAwait(false);
        LogAccountLocked(user.Id, duration.TotalMinutes);
        return Locked(next, now);
    }

    /// <summary>Elige el estado más restrictivo entre el de memoria y el persistido.</summary>
    private static LockoutState Stronger(LockoutState memory, LockoutState persisted, DateTimeOffset now)
    {
        if (memory.IsLockedAt(now) || persisted.IsLockedAt(now))
        {
            return (memory.LockoutEndUtc ?? DateTimeOffset.MinValue) >= (persisted.LockoutEndUtc ?? DateTimeOffset.MinValue) ? memory : persisted;
        }

        return (persisted.Level, persisted.FailedCount).CompareTo((memory.Level, memory.FailedCount)) >= 0 ? persisted : memory;
    }

    private static LoginResult Locked(LockoutState state, DateTimeOffset now) =>
        new(LoginStatus.TemporarilyLocked, state.LockoutEndUtc is { } end ? end - now : null);

    private void OnSessionEnded(object? sender, SessionEndedEventArgs e)
    {
        (AuditEventType type, string detail) = e.Reason switch
        {
            SessionEndReason.IdleTimeout => (AuditEventType.SessionTimedOut, "motivo=inactividad"),
            SessionEndReason.ApplicationExit => (AuditEventType.Logout, "motivo=salida-aplicacion"),
            SessionEndReason.SecurityChange => (AuditEventType.Logout, "motivo=cambio-seguridad"),
            _ => (AuditEventType.Logout, "motivo=usuario"),
        };

        // IAuditLog nunca lanza (registra el fallo en el log); se guarda la tarea para que LogoutAsync pueda esperarla.
        Volatile.Write(ref _lastSessionAudit, _auditLog.WriteAsync(new AuditEvent(type, e.Session.UserId, e.Session.UserName, Detail: detail)));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Hash de contraseña actualizado a los parámetros actuales para el usuario {UserId}.")]
    private partial void LogPasswordRehashed(Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Inicio de sesión correcto del usuario {UserId} con rol {Role}.")]
    private partial void LogLoginSucceeded(Guid userId, UserRole role);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cuenta {UserId} bloqueada {Minutes} min por intentos fallidos.")]
    private partial void LogAccountLocked(Guid userId, double minutes);
}
