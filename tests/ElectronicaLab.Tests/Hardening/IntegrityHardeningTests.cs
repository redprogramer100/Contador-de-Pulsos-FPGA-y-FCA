using System.Security.AccessControl;
using System.Security.Principal;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Email;
using ElectronicaLab.Infrastructure.Measurement;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Hardening;

/// <summary>Correcciones QA-001, QA-003, QA-004, QA-006, QA-014, QA-018 y QA-020.</summary>
[Trait("Category", "Integration")]
public sealed class IntegrityHardeningTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private IdentityTestContext _context = null!;

    public async Task InitializeAsync() => _context = await IdentityTestContext.CreateAsync();

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private StoragePaths Paths() => new(Options.Create(new StorageOptions { DataDirectory = _directory }));

    private InstallationIntegrityChecker CreateChecker() =>
        new(
            _context.Database,
            _context.Integrity,
            _context.SecretStore,
            new SmtpSettingsStore(Paths(), _context.SecretStore, _context.Session, _context.AuditLog, NullLogger<SmtpSettingsStore>.Instance),
            new CalibrationFileStore(Paths(), _context.SecretStore, NullLogger<CalibrationFileStore>.Instance),
            _context.AuditLog,
            NullLogger<InstallationIntegrityChecker>.Instance);

    private Task<AccountCreationResult> CreateAdministratorAsync() => _context.FirstRun.CreateInitialAdministratorAsync(
        new CreateAccountRequest("jefe", "jefe@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword));

    [Fact]
    public async Task IntegrityCheck_UntouchedInstallation_IsIntact()
    {
        // Arrange
        await CreateAdministratorAsync();
        await _context.AddUserAsync();

        // Act
        InstallationIntegrityResult result = await CreateChecker().CheckAsync();

        // Assert
        Assert.True(result.IsIntact, string.Join(" | ", result.Problems));
    }

    [Fact]
    public async Task IntegrityCheck_RoleEditedInDatabase_IsDetectedAndAudited()
    {
        // Arrange: un Operador se hace Administrador editando la BD
        await CreateAdministratorAsync();
        await _context.AddUserAsync();
        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            User operatorUser = await db.Users.SingleAsync(user => user.NormalizedUserName == "ANA");
            operatorUser.Role = UserRole.Administrator;
            await db.SaveChangesAsync();
        }

        // Act
        InstallationIntegrityResult result = await CreateChecker().CheckAsync();

        // Assert
        Assert.False(result.IsIntact);
        Assert.Contains(result.Problems, problem => problem.Contains("1 usuario", StringComparison.Ordinal));
        AuditChainVerification chain = await _context.AuditLog.VerifyChainAsync();
        Assert.True(chain.IsIntact);
    }

    [Fact]
    public async Task Login_UserEditedInDatabase_IsRejectedGenerically()
    {
        // Arrange
        await _context.AddUserAsync();
        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            User user = await db.Users.SingleAsync();
            user.Role = UserRole.Administrator;
            await db.SaveChangesAsync();
        }

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.False(_context.Session.IsAuthenticated);
    }

    [Fact]
    public async Task IntegrityCheck_KeysExistButUsersDeleted_IsDetected()
    {
        // Arrange
        await CreateAdministratorAsync();
        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            await db.Users.ExecuteDeleteAsync();
        }

        // Act
        bool setupRequired = await _context.FirstRun.IsSetupRequiredAsync();
        InstallationIntegrityResult result = await CreateChecker().CheckAsync();

        // Assert
        Assert.False(setupRequired);
        Assert.False(result.IsIntact);
    }

    [Fact]
    public async Task IntegrityCheck_SmtpFileEdited_IsDetected()
    {
        // Arrange
        await CreateAdministratorAsync();
        _context.Session.BeginSession(new UserSession(Guid.NewGuid(), "jefe", "jefe@lab.com", UserRole.Administrator, _context.Clock.GetUtcNow()));
        var smtp = new SmtpSettingsStore(Paths(), _context.SecretStore, _context.Session, _context.AuditLog, NullLogger<SmtpSettingsStore>.Instance);
        await smtp.SaveAsync(new SmtpSettings("smtp.gmail.com", 587, false, "lab@gmail.com", "lab@gmail.com", "Lab"), "abcd efgh ijkl mnop");
        string path = Path.Combine(_directory, "smtp.json");
        await File.WriteAllTextAsync(path, (await File.ReadAllTextAsync(path)).Replace("587", "25", StringComparison.Ordinal));

        // Act
        InstallationIntegrityResult result = await CreateChecker().CheckAsync();

        // Assert
        Assert.Contains(result.Problems, problem => problem.Contains("smtp.json", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FirstRun_FreshInstallation_IsStillOffered()
    {
        Assert.True(await _context.FirstRun.IsSetupRequiredAsync());
    }

    [Fact]
    public async Task AuditAnchor_Forged_IsDetected()
    {
        // Arrange
        await _context.AuditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed));
        await _context.SecretStore.SetAsync(SecretNames.AuditAnchor, "v1|1|hash-falso|firma-falsa");

        // Act
        AuditChainVerification result = await _context.AuditLog.VerifyChainAsync();

        // Assert
        Assert.False(result.IsIntact);
    }

    [Fact]
    public async Task AuditAnchor_DatabaseAheadOfAnchor_IsAccepted()
    {
        // Arrange: simula un corte entre guardar la entrada y actualizar el ancla
        await _context.AuditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed, Detail: "1"));
        string? anchorAfterFirst = await _context.SecretStore.GetAsync(SecretNames.AuditAnchor);
        await _context.AuditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed, Detail: "2"));
        await _context.SecretStore.SetAsync(SecretNames.AuditAnchor, anchorAfterFirst!);

        // Act
        AuditChainVerification result = await _context.AuditLog.VerifyChainAsync();

        // Assert
        Assert.True(result.IsIntact);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentPassword_IsAuditedAndLockClosesSession()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Act
        for (int attempt = 0; attempt < _context.SecurityOptions.MaxFailedLoginAttempts; attempt++)
        {
            await _context.Accounts.ChangePasswordAsync(new ChangePasswordRequest("mala-" + attempt, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));
        }

        // Assert
        Assert.False(_context.Session.IsAuthenticated);
        User user = await _context.GetUserAsync();
        Assert.NotNull(user.LockoutEndUtc);
        _context.Session.BeginSession(new UserSession(Guid.NewGuid(), "admin", "admin@lab.com", UserRole.Administrator, _context.Clock.GetUtcNow()));
        IReadOnlyList<AuditRecord> records = await _context.AuditLog.QueryAsync(new AuditQuery(EventType: AuditEventType.ReauthenticationFailed));
        Assert.Equal(_context.SecurityOptions.MaxFailedLoginAttempts, records.Count);
    }

    [Theory]
    [InlineData(0, 20, 1, 600_000)]
    [InlineData(15, 5, 30, 700_000)]
    public void SecurityBaseline_Enforce_KeepsMinimums(int idle, int attempts, int lockoutMax, int iterations)
    {
        // Arrange
        var options = new SecurityOptions { SessionIdleTimeoutMinutes = idle, MaxFailedLoginAttempts = attempts, LockoutMaxMinutes = lockoutMax, Pbkdf2Iterations = iterations };

        // Act
        SecurityBaseline.Enforce(options);

        // Assert
        Assert.True(options.SessionIdleTimeoutMinutes >= SecurityBaseline.MinSessionIdleTimeoutMinutes);
        Assert.True(options.MaxFailedLoginAttempts <= SecurityBaseline.MaxFailedLoginAttemptsCeiling);
        Assert.True(options.LockoutMaxMinutes >= SecurityBaseline.MinLockoutMaxMinutes);
        Assert.True(options.Pbkdf2Iterations >= iterations);
    }

    [Theory]
    [InlineData(IEmailTemplateRenderer.ResetCodeTemplate)]
    [InlineData(IEmailTemplateRenderer.PasswordChangedTemplate)]
    public void Templates_AllPlaceholdersReplaced_ValuesEscapedAndNoRemoteResources(string template)
    {
        // Arrange
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["UserName"] = "<script>alert(1)</script>",
            ["Code"] = "12345678",
            ["LifetimeMinutes"] = "15",
            ["When"] = "06/11/2026 10:00",
            ["Machine"] = "PC-LAB",
        };

        // Act
        string? html = new EmbeddedEmailTemplateRenderer().Render(template, values);

        // Assert
        Assert.NotNull(html);
        Assert.DoesNotContain("{{", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("http://", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Templates_MissingValue_Throws()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new EmbeddedEmailTemplateRenderer().Render(IEmailTemplateRenderer.ResetCodeTemplate, new Dictionary<string, string>()));
    }

    [Fact]
    public async Task Notifier_WithTemplates_SendsDesignerHtml()
    {
        // Arrange
        IEmailSender sender = Substitute.For<IEmailSender>();
        sender.IsConfiguredAsync(Arg.Any<CancellationToken>()).Returns(true);
        var notifier = new SecurityEmailNotifier(sender, _context.Clock, NullLogger<SecurityEmailNotifier>.Instance, new EmbeddedEmailTemplateRenderer());

        // Act
        notifier.QueueResetCode("ana@lab.com", "ana", "12345678", 15);
        await notifier.WhenAllDeliveredAsync();

        // Assert
        await sender.Received(1).SendAsync(
            Arg.Is<EmailMessage>(message => message.HtmlBody!.Contains("12345678", StringComparison.Ordinal) && message.HtmlBody.Length > 1000),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public void LoginRequest_ToString_HidesUserNameToo()
    {
        Assert.DoesNotContain("ana", new LoginRequest("ana", "secreto").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void StoragePaths_NewDataDirectory_IsPrivateToCurrentUser()
    {
        // Act
        Paths().EnsureDataDirectory();

        // Assert
        DirectorySecurity security = new DirectoryInfo(_directory).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        AuthorizationRuleCollection rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier));
        SecurityIdentifier current = WindowsIdentity.GetCurrent().User!;
        var allowed = rules.Cast<FileSystemAccessRule>().Select(rule => (SecurityIdentifier)rule.IdentityReference).ToHashSet();
        Assert.Contains(current, allowed);
        Assert.DoesNotContain(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), allowed);
    }
}
