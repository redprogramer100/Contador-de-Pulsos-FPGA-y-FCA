using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Accounts;

/// <summary>Operaciones del usuario autenticado sobre su propia cuenta: cambio de contraseña y regeneración de códigos.</summary>
public sealed partial class AccountService : IAccountService
{
    private const string NotAuthenticatedMessage = "Tu sesión ha terminado. Vuelve a iniciar sesión.";
    private const string WrongCurrentPasswordMessage = "La contraseña actual no es correcta.";
    private const string LockedMessage = "Demasiados intentos con una contraseña incorrecta. Por seguridad se cerró la sesión; espera unos minutos y vuelve a entrar.";

    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly AccountRequestValidator _validator;
    private readonly RecoveryCodeIssuer _recoveryCodeIssuer;
    private readonly SecurityEmailNotifier _notifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AccountService> _logger;
    private readonly CurrentUserReauthenticator _reauthenticator;

    /// <summary>Crea el servicio.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo.</param>
    /// <param name="passwordHasher">Hasher.</param>
    /// <param name="sessionService">Sesión actual.</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="validator">Validador de contraseñas.</param>
    /// <param name="recoveryCodeIssuer">Emisor de códigos de recuperación.</param>
    /// <param name="notifier">Avisos por correo.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="logger">Log técnico.</param>
    /// <param name="securityOptions">Bloqueo progresivo, también para la reautenticación (QA-004).</param>
    public AccountService(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ISessionService sessionService,
        IAuditLog auditLog,
        AccountRequestValidator validator,
        RecoveryCodeIssuer recoveryCodeIssuer,
        SecurityEmailNotifier notifier,
        TimeProvider timeProvider,
        ILogger<AccountService> logger,
        IOptions<SecurityOptions> securityOptions)
    {
        ArgumentNullException.ThrowIfNull(securityOptions);
        _unitOfWorkFactory = unitOfWorkFactory;
        _passwordHasher = passwordHasher;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _validator = validator;
        _recoveryCodeIssuer = recoveryCodeIssuer;
        _notifier = notifier;
        _timeProvider = timeProvider;
        _logger = logger;
        _reauthenticator = new CurrentUserReauthenticator(unitOfWorkFactory, passwordHasher, sessionService, auditLog, timeProvider, securityOptions.Value);
    }

    /// <inheritdoc />
    public async Task<PasswordOperationResult> ChangePasswordAsync(ChangePasswordRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_sessionService.Current is not { } session)
        {
            return Failure(NotAuthenticatedMessage);
        }

        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByIdAsync(session.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || !user.IsActive)
        {
            return Failure(NotAuthenticatedMessage);
        }

        string current = request.CurrentPassword ?? string.Empty;
        string? reauthenticationError = await ReauthenticateAsync(user, current, "operacion=cambio-contrasena", cancellationToken).ConfigureAwait(false);
        if (reauthenticationError is not null)
        {
            return Failure(reauthenticationError);
        }

        var errors = new List<string>(_validator.ValidateNewPassword(request.NewPassword, request.ConfirmPassword, user.UserName, user.Email));
        if (string.Equals(current, request.NewPassword, StringComparison.Ordinal))
        {
            errors.Add("La nueva contraseña debe ser distinta de la actual.");
        }

        if (errors.Count > 0)
        {
            return new PasswordOperationResult(false, errors);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        string newHash = await Task.Run(() => _passwordHasher.Hash(request.NewPassword), cancellationToken).ConfigureAwait(false);
        user.ApplyNewPassword(newHash, now);
        await unitOfWork.ResetCodes.InvalidateAllAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.PasswordChanged, user.Id, user.UserName), cancellationToken).ConfigureAwait(false);
        _notifier.QueuePasswordChanged(user.Email, user.UserName);
        LogPasswordChanged(user.Id);
        return new PasswordOperationResult(true, []);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> RegenerateRecoveryCodesAsync(string currentPassword, CancellationToken cancellationToken = default)
    {
        if (_sessionService.Current is not { } session)
        {
            return [];
        }

        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByIdAsync(session.UserId, cancellationToken).ConfigureAwait(false);
        if (user is null || !user.IsActive)
        {
            return [];
        }

        string password = currentPassword ?? string.Empty;
        if (await ReauthenticateAsync(user, password, "operacion=regenerar-codigos", cancellationToken).ConfigureAwait(false) is not null)
        {
            return [];
        }

        await unitOfWork.RecoveryCodes.DeleteAllAsync(user.Id, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> codes = _recoveryCodeIssuer.Issue(unitOfWork, user.Id);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.RecoveryCodesRegenerated, user.Id, user.UserName), cancellationToken).ConfigureAwait(false);
        return codes;
    }

    private static PasswordOperationResult Failure(string message) => new(false, [message]);

    /// <summary>
    /// Verifica la contraseña actual dentro de una sesión (<see cref="CurrentUserReauthenticator"/>: cuenta para el
    /// bloqueo, se audita y, si bloquea, cierra la sesión; QA-004).
    /// </summary>
    /// <remarks>
    /// Si es correcta, los fallos consecutivos se ponen a cero en <paramref name="user"/> (QA2-012) y se guardan con el
    /// resto de la operación, en la misma unidad de trabajo.
    /// </remarks>
    /// <returns><c>null</c> si es correcta; si no, el mensaje para el usuario.</returns>
    private async Task<string?> ReauthenticateAsync(User user, string password, string operation, CancellationToken cancellationToken)
    {
        switch (await _reauthenticator.VerifyAsync(user, password, operation, cancellationToken).ConfigureAwait(false))
        {
            case ReauthenticationStatus.Verified:
                CurrentUserReauthenticator.ResetFailedAttempts(user);
                return null;
            case ReauthenticationStatus.WrongPassword:
                return WrongCurrentPasswordMessage;
            default:
                return LockedMessage;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "El usuario {UserId} cambió su contraseña.")]
    private partial void LogPasswordChanged(Guid userId);
}
