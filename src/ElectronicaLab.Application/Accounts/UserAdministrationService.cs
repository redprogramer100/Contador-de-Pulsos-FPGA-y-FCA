using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Application.Accounts;

/// <summary>
/// Administración de usuarios (solo administradores). La pantalla llega en la iteración 2, pero la lógica y las
/// comprobaciones de rol ya están aquí para que no dependan de ocultar botones.
/// </summary>
public sealed partial class UserAdministrationService : IUserAdministrationService
{
    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ISecretCodeGenerator _codeGenerator;
    private readonly ISessionService _sessionService;
    private readonly IAuditLog _auditLog;
    private readonly AccountRequestValidator _validator;
    private readonly RecoveryCodeIssuer _recoveryCodeIssuer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<UserAdministrationService> _logger;

    /// <summary>Crea el servicio.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo.</param>
    /// <param name="passwordHasher">Hasher.</param>
    /// <param name="codeGenerator">Generador de contraseñas temporales.</param>
    /// <param name="sessionService">Sesión actual (comprobación de rol).</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="validator">Validador de altas.</param>
    /// <param name="recoveryCodeIssuer">Emisor de códigos de recuperación.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="logger">Log técnico.</param>
    public UserAdministrationService(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ISecretCodeGenerator codeGenerator,
        ISessionService sessionService,
        IAuditLog auditLog,
        AccountRequestValidator validator,
        RecoveryCodeIssuer recoveryCodeIssuer,
        TimeProvider timeProvider,
        ILogger<UserAdministrationService> logger)
    {
        _unitOfWorkFactory = unitOfWorkFactory;
        _passwordHasher = passwordHasher;
        _codeGenerator = codeGenerator;
        _sessionService = sessionService;
        _auditLog = auditLog;
        _validator = validator;
        _recoveryCodeIssuer = recoveryCodeIssuer;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UserSummary>> ListUsersAsync(CancellationToken cancellationToken = default)
    {
        RequireAdministrator();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<User> users = await unitOfWork.Users.ListAsync(cancellationToken).ConfigureAwait(false);
        return users
            .OrderBy(user => user.UserName, StringComparer.CurrentCultureIgnoreCase)
            .Select(user => new UserSummary(user.Id, user.UserName, user.Email, user.Role, user.IsActive, user.LockoutEndUtc > now, user.LastLoginUtc))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<AccountCreationResult> CreateUserAsync(CreateAccountRequest request, UserRole role, CancellationToken cancellationToken = default)
    {
        UserSession admin = RequireAdministrator();
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<string> errors = _validator.Validate(request);
        if (errors.Count > 0)
        {
            return new AccountCreationResult(AccountCreationStatus.ValidationFailed, errors, []);
        }

        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        string normalizedUserName = IdentityNormalizer.NormalizeUserName(request.UserName);
        string normalizedEmail = IdentityNormalizer.NormalizeEmail(request.Email);
        if (await unitOfWork.Users.FindByUserNameAsync(normalizedUserName, cancellationToken).ConfigureAwait(false) is not null
            || await unitOfWork.Users.FindByEmailAsync(normalizedEmail, cancellationToken).ConfigureAwait(false) is not null)
        {
            return new AccountCreationResult(AccountCreationStatus.Duplicate, ["Ya existe una cuenta con ese usuario o correo."], []);
        }

        DateTimeOffset now = _timeProvider.GetUtcNow();
        var user = new User
        {
            Id = Guid.NewGuid(),
            UserName = request.UserName.Trim(),
            NormalizedUserName = normalizedUserName,
            Email = request.Email.Trim(),
            NormalizedEmail = normalizedEmail,
            PasswordHash = await Task.Run(() => _passwordHasher.Hash(request.Password), cancellationToken).ConfigureAwait(false),
            Role = role,
            IsActive = true,
            CreatedUtc = now,
            PasswordChangedUtc = now,
            SecurityStamp = Guid.NewGuid(),
        };
        unitOfWork.Users.Add(user);
        IReadOnlyList<string> codes = _recoveryCodeIssuer.Issue(unitOfWork, user.Id);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.UserCreated, user.Id, user.UserName, admin.UserId, $"rol={role}"), cancellationToken).ConfigureAwait(false);
        return new AccountCreationResult(AccountCreationStatus.Success, [], codes);
    }

    /// <inheritdoc />
    public async Task<PasswordOperationResult> SetActiveAsync(Guid userId, bool isActive, CancellationToken cancellationToken = default)
    {
        UserSession admin = RequireAdministrator();
        if (!isActive && userId == admin.UserId)
        {
            return new PasswordOperationResult(false, ["No puedes desactivar tu propia cuenta."]);
        }

        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User? user = await unitOfWork.Users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false);
        if (user is null)
        {
            return new PasswordOperationResult(false, ["El usuario ya no existe."]);
        }

        if (!isActive && user.Role == UserRole.Administrator && user.IsActive)
        {
            IReadOnlyList<User> all = await unitOfWork.Users.ListAsync(cancellationToken).ConfigureAwait(false);
            if (all.Count(candidate => candidate.Role == UserRole.Administrator && candidate.IsActive) <= 1)
            {
                return new PasswordOperationResult(false, ["No se puede desactivar al último administrador activo."]);
            }
        }

        user.IsActive = isActive;
        user.SecurityStamp = Guid.NewGuid();
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await _auditLog.WriteAsync(
            new AuditEvent(AuditEventType.UserActivationChanged, user.Id, user.UserName, admin.UserId, isActive ? "activo=si" : "activo=no"),
            cancellationToken).ConfigureAwait(false);
        return new PasswordOperationResult(true, []);
    }

    /// <inheritdoc />
    public async Task<string> ForcePasswordResetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        UserSession admin = RequireAdministrator();
        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        User user = await unitOfWork.Users.FindByIdAsync(userId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("El usuario indicado no existe.");

        string temporaryPassword = _codeGenerator.GenerateTemporaryPassword();
        DateTimeOffset now = _timeProvider.GetUtcNow();
        string hash = await Task.Run(() => _passwordHasher.Hash(temporaryPassword), cancellationToken).ConfigureAwait(false);
        user.ApplyNewPassword(hash, now, mustChangePassword: true);
        await unitOfWork.ResetCodes.InvalidateAllAsync(user.Id, now, cancellationToken).ConfigureAwait(false);
        await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _auditLog.WriteAsync(new AuditEvent(AuditEventType.PasswordResetForcedByAdmin, user.Id, user.UserName, admin.UserId), cancellationToken).ConfigureAwait(false);
        LogForcedReset(admin.UserId, user.Id);
        return temporaryPassword;
    }

    private UserSession RequireAdministrator()
    {
        UserSession? session = _sessionService.Current;
        if (session is null || session.Role != UserRole.Administrator)
        {
            throw new UnauthorizedAccessException("Esta operación solo la puede realizar un administrador.");
        }

        return session;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "El administrador {AdminId} forzó el restablecimiento del usuario {UserId}.")]
    private partial void LogForcedReset(Guid adminId, Guid userId);
}
