using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Persistence;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Application.Accounts;

/// <summary>
/// Asistente de primer arranque: crea el primer administrador (no existen credenciales por defecto), las claves HMAC
/// de la instalación y los códigos de recuperación. Ver ADR 0002.
/// </summary>
public sealed partial class FirstRunSetupService : IFirstRunSetupService, IDisposable
{
    private readonly IIdentityUnitOfWorkFactory _unitOfWorkFactory;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ISecretStore _secretStore;
    private readonly IAuditLog _auditLog;
    private readonly AccountRequestValidator _validator;
    private readonly RecoveryCodeIssuer _recoveryCodeIssuer;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FirstRunSetupService> _logger;

    // Evita que un doble clic cree dos administradores en paralelo.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Crea el servicio.</summary>
    /// <param name="unitOfWorkFactory">Fábrica de unidades de trabajo.</param>
    /// <param name="passwordHasher">Hasher de contraseñas.</param>
    /// <param name="secretStore">Almacén DPAPI (claves HMAC).</param>
    /// <param name="auditLog">Auditoría.</param>
    /// <param name="validator">Validador de altas.</param>
    /// <param name="recoveryCodeIssuer">Emisor de códigos de recuperación.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="logger">Log técnico.</param>
    public FirstRunSetupService(
        IIdentityUnitOfWorkFactory unitOfWorkFactory,
        IPasswordHasher passwordHasher,
        ISecretStore secretStore,
        IAuditLog auditLog,
        AccountRequestValidator validator,
        RecoveryCodeIssuer recoveryCodeIssuer,
        TimeProvider timeProvider,
        ILogger<FirstRunSetupService> logger)
    {
        _unitOfWorkFactory = unitOfWorkFactory;
        _passwordHasher = passwordHasher;
        _secretStore = secretStore;
        _auditLog = auditLog;
        _validator = validator;
        _recoveryCodeIssuer = recoveryCodeIssuer;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<bool> IsSetupRequiredAsync(CancellationToken cancellationToken = default)
    {
        await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
        return await IsFreshInstallationAsync(unitOfWork, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// El asistente solo procede si no hay NINGÚN usuario y aún no existen las claves de la instalación (QA-001).
    /// Una BD con usuarios pero sin administrador activo, o claves sin usuarios, es una instalación dañada o manipulada:
    /// la verificación de integridad del arranque lo detecta y lo explica en lugar de reabrir el asistente.
    /// </summary>
    private async Task<bool> IsFreshInstallationAsync(IIdentityUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        if (await unitOfWork.Users.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        return await _secretStore.GetAsync(SecretNames.CodeHmacKey, cancellationToken).ConfigureAwait(false) is null;
    }

    /// <inheritdoc />
    public async Task<AccountCreationResult> CreateInitialAdministratorAsync(CreateAccountRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<string> errors = _validator.Validate(request);
        if (errors.Count > 0)
        {
            return new AccountCreationResult(AccountCreationStatus.ValidationFailed, errors, []);
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using IIdentityUnitOfWork unitOfWork = await _unitOfWorkFactory.CreateAsync(cancellationToken).ConfigureAwait(false);
            if (!await IsFreshInstallationAsync(unitOfWork, cancellationToken).ConfigureAwait(false))
            {
                return new AccountCreationResult(AccountCreationStatus.SetupAlreadyCompleted, ["La configuración inicial ya se completó. Inicia sesión."], []);
            }

            string normalizedUserName = IdentityNormalizer.NormalizeUserName(request.UserName);
            string normalizedEmail = IdentityNormalizer.NormalizeEmail(request.Email);
            if (await unitOfWork.Users.FindByUserNameAsync(normalizedUserName, cancellationToken).ConfigureAwait(false) is not null
                || await unitOfWork.Users.FindByEmailAsync(normalizedEmail, cancellationToken).ConfigureAwait(false) is not null)
            {
                return new AccountCreationResult(AccountCreationStatus.Duplicate, ["Ya existe una cuenta con ese usuario o correo."], []);
            }

            // Claves por instalación: se crean antes de emitir códigos porque el HMAC las necesita.
            await _secretStore.GetOrCreateKeyAsync(SecretNames.CodeHmacKey, cancellationToken).ConfigureAwait(false);
            await _secretStore.GetOrCreateKeyAsync(SecretNames.AuditHmacKey, cancellationToken).ConfigureAwait(false);

            DateTimeOffset now = _timeProvider.GetUtcNow();
            var user = new User
            {
                Id = Guid.NewGuid(),
                UserName = request.UserName.Trim(),
                NormalizedUserName = normalizedUserName,
                Email = request.Email.Trim(),
                NormalizedEmail = normalizedEmail,
                PasswordHash = await Task.Run(() => _passwordHasher.Hash(request.Password), cancellationToken).ConfigureAwait(false),
                Role = UserRole.Administrator,
                IsActive = true,
                CreatedUtc = now,
                PasswordChangedUtc = now,
                SecurityStamp = Guid.NewGuid(),
            };
            unitOfWork.Users.Add(user);
            IReadOnlyList<string> codes = _recoveryCodeIssuer.Issue(unitOfWork, user.Id);
            await unitOfWork.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            await _auditLog.WriteAsync(new AuditEvent(AuditEventType.InitialAdministratorCreated, user.Id, user.UserName), cancellationToken).ConfigureAwait(false);
            LogAdministratorCreated(user.Id);
            return new AccountCreationResult(AccountCreationStatus.Success, [], codes);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "Primer administrador creado ({UserId}).")]
    private partial void LogAdministratorCreated(Guid userId);
}
