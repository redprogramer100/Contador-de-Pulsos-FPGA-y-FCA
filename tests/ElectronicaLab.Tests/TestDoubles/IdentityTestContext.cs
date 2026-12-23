using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Auditing;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>
/// Monta los casos de uso de identidad sobre SQLite en memoria con repositorios, HMAC y auditoría reales, y un hasher
/// rápido. El correo y el generador de códigos son sustitutos para poder conocer el código "enviado".
/// </summary>
public sealed class IdentityTestContext : IAsyncDisposable
{
    public const string EmailCode = "12345678";
    public const string StrongPassword = "caballo correcto bateria grapa";
    public const string NewStrongPassword = "otra frase larga y segura 2026";

    private IdentityTestContext(SqliteTestDatabase database)
    {
        Database = database;
        Integrity = new IntegrityKeyProvider(SecretStore);
        UnitOfWorkFactory = new IdentityUnitOfWorkFactory(database, Integrity, NullLogger<IdentityUnitOfWorkFactory>.Instance);
        CodeHasher = new HmacCodeHasher(SecretStore);
        Generator.GenerateNumericCode(Arg.Any<int>()).Returns(EmailCode);
        Generator.GenerateRecoveryCodes(Arg.Any<int>()).Returns(call => Enumerable.Range(1, call.Arg<int>()).Select(i => $"AAAA-BBBB-CCCC-{i:D4}").ToList());
        EmailSender.IsConfiguredAsync(Arg.Any<CancellationToken>()).Returns(true);

        Session = new SessionService(Clock, Options.Create(SecurityOptions), NullLogger<SessionService>.Instance);
        AuditLog = new HmacAuditLog(database, SecretStore, Session, Clock, NullLogger<HmacAuditLog>.Instance);
        var policy = new PasswordPolicy(Options.Create(SecurityOptions));
        Validator = new AccountRequestValidator(policy);
        RecoveryIssuer = new RecoveryCodeIssuer(Generator, CodeHasher, Clock, Options.Create(ResetOptions));
        Notifier = new SecurityEmailNotifier(EmailSender, Clock, NullLogger<SecurityEmailNotifier>.Instance);

        Authentication = new AuthenticationService(
            UnitOfWorkFactory, Hasher, Session, AuditLog, Clock, new UnknownUserLockoutTracker(), Options.Create(SecurityOptions), NullLogger<AuthenticationService>.Instance);
        PasswordReset = new PasswordResetService(
            UnitOfWorkFactory, Hasher, CodeHasher, Generator, EmailSender, AuditLog, Validator, Notifier,
            new ResetAttemptLimiter(Clock), Clock, Options.Create(ResetOptions), NullLogger<PasswordResetService>.Instance)
        {
            MinimumRequestDuration = TimeSpan.Zero,
        };
        FirstRun = new FirstRunSetupService(UnitOfWorkFactory, Hasher, SecretStore, AuditLog, Validator, RecoveryIssuer, Clock, NullLogger<FirstRunSetupService>.Instance);
        Accounts = new AccountService(UnitOfWorkFactory, Hasher, Session, AuditLog, Validator, RecoveryIssuer, Notifier, Clock, NullLogger<AccountService>.Instance, Options.Create(SecurityOptions));
    }

    public SqliteTestDatabase Database { get; }

    public ManualTimeProvider Clock { get; } = new();

    public InMemorySecretStore SecretStore { get; } = new();

    public FakePasswordHasher Hasher { get; } = new();

    public ISecretCodeGenerator Generator { get; } = Substitute.For<ISecretCodeGenerator>();

    public IEmailSender EmailSender { get; } = Substitute.For<IEmailSender>();

    public SecurityOptions SecurityOptions { get; } = new();

    public PasswordResetOptions ResetOptions { get; } = new();

    public IntegrityKeyProvider Integrity { get; }

    public IdentityUnitOfWorkFactory UnitOfWorkFactory { get; }

    public HmacCodeHasher CodeHasher { get; }

    public SessionService Session { get; }

    public IAuditLog AuditLog { get; }

    public AccountRequestValidator Validator { get; }

    public RecoveryCodeIssuer RecoveryIssuer { get; }

    public SecurityEmailNotifier Notifier { get; }

    public AuthenticationService Authentication { get; }

    public PasswordResetService PasswordReset { get; }

    public FirstRunSetupService FirstRun { get; }

    public AccountService Accounts { get; }

    public static async Task<IdentityTestContext> CreateAsync() => new(await SqliteTestDatabase.CreateAsync());

    /// <summary>Crea un usuario directamente (con códigos de recuperación) y devuelve sus códigos.</summary>
    public async Task<IReadOnlyList<string>> AddUserAsync(
        string userName = "ana",
        string email = "ana@lab.com",
        string password = StrongPassword,
        UserRole role = UserRole.Operator,
        bool isActive = true,
        bool mustChangePassword = false)
    {
        await using var unitOfWork = await UnitOfWorkFactory.CreateAsync();
        DateTimeOffset now = Clock.GetUtcNow();
        var user = new User
        {
            Id = Guid.NewGuid(),
            UserName = userName,
            NormalizedUserName = IdentityNormalizer.NormalizeUserName(userName),
            Email = email,
            NormalizedEmail = IdentityNormalizer.NormalizeEmail(email),
            PasswordHash = Hasher.Hash(password),
            Role = role,
            IsActive = isActive,
            MustChangePassword = mustChangePassword,
            CreatedUtc = now,
            PasswordChangedUtc = now,
            SecurityStamp = Guid.NewGuid(),
        };
        unitOfWork.Users.Add(user);
        IReadOnlyList<string> codes = RecoveryIssuer.Issue(unitOfWork, user.Id);
        await unitOfWork.SaveChangesAsync();
        return codes;
    }

    public async Task<User> GetUserAsync(string userName = "ana")
    {
        await using var unitOfWork = await UnitOfWorkFactory.CreateAsync();
        return await unitOfWork.Users.FindByUserNameAsync(IdentityNormalizer.NormalizeUserName(userName))
            ?? throw new InvalidOperationException("Usuario de prueba no encontrado.");
    }

    public async ValueTask DisposeAsync()
    {
        await Notifier.WhenAllDeliveredAsync();
        Session.Dispose();
        FirstRun.Dispose();
        ((IDisposable)AuditLog).Dispose();
        await Database.DisposeAsync();
    }
}
