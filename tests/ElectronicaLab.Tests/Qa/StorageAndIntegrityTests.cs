using System.Text;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.DependencyInjection;
using ElectronicaLab.Infrastructure.Email;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Qa;

/// <summary>QA iteración 1: rutas, secretos DPAPI, smtp.json, cadena de auditoría y remitente DEBUG.</summary>
[Trait("Category", "QA")]
public sealed class StorageAndIntegrityTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-qa", Guid.NewGuid().ToString("N"));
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

    private StoragePaths Paths(string databaseFileName = "electronicalab.db") =>
        new(Options.Create(new StorageOptions { DataDirectory = _directory, DatabaseFileName = databaseFileName }));

    private SmtpSettingsStore CreateSmtpStore() =>
        new(Paths(), _context.SecretStore, _context.Session, _context.AuditLog, NullLogger<SmtpSettingsStore>.Instance);

    // ---------- Rutas ----------

    [Theory]
    [InlineData(@"..\..\fuera.db")]
    [InlineData(@"C:\Windows\Temp\fuera.db")]
    [InlineData("../fuera.db")]
    public void StoragePaths_DatabaseFileNameWithFolders_StaysInsideDataDirectory(string fileName)
    {
        // Act
        StoragePaths paths = Paths(fileName);

        // Assert
        Assert.Equal(Path.GetFullPath(_directory), Path.GetDirectoryName(paths.DatabasePath));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"carpeta\")]
    public void StoragePaths_EmptyDatabaseFileName_Throws(string fileName)
    {
        // Act / Assert
        Assert.Throws<InvalidOperationException>(() => Paths(fileName));
    }

    [Theory]
    [InlineData("../smtp-password")]
    [InlineData(@"..\code-hmac-key")]
    [InlineData("SMTP-PASSWORD")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task DpapiSecretStore_NameOutsideWhitelist_IsRejected(string name)
    {
        // Arrange
        using var store = new DpapiSecretStore(Paths(), NullLogger<DpapiSecretStore>.Instance);

        // Act / Assert
        await Assert.ThrowsAsync<ArgumentException>(() => store.SetAsync(name, "x"));
    }

    [Fact]
    public async Task DpapiSecretStore_CorruptedKeyFile_ThrowsAndDoesNotRegenerateSilently()
    {
        // Arrange
        using var store = new DpapiSecretStore(Paths(), NullLogger<DpapiSecretStore>.Instance);
        await store.GetOrCreateKeyAsync(SecretNames.AuditHmacKey);
        string keyFile = Path.Combine(_directory, "secrets", "audit-hmac-key.bin");
        await File.WriteAllBytesAsync(keyFile, Encoding.UTF8.GetBytes("basura"));

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.GetOrCreateKeyAsync(SecretNames.AuditHmacKey));

        // Assert: el archivo dañado se conserva (no se sustituye por una clave nueva)
        Assert.Equal("basura", await File.ReadAllTextAsync(keyFile));
    }

    [Fact]
    public async Task DpapiSecretStore_CorruptedSmtpPassword_ReturnsNullInsteadOfThrowing()
    {
        // Arrange
        using var store = new DpapiSecretStore(Paths(), NullLogger<DpapiSecretStore>.Instance);
        await store.SetAsync(SecretNames.SmtpPassword, "abcd efgh ijkl mnop");
        await File.WriteAllBytesAsync(Path.Combine(_directory, "secrets", "smtp-password.bin"), [1, 2, 3]);

        // Act
        string? value = await store.GetAsync(SecretNames.SmtpPassword);

        // Assert
        Assert.Null(value);
    }

    // ---------- smtp.json ----------

    [Theory]
    [InlineData("{ esto no es json")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"Host\":\"servidor con espacios\",\"Port\":587,\"UseImplicitTls\":false,\"UserName\":\"u\",\"FromAddress\":\"a@b.com\",\"FromName\":\"X\"}")]
    [InlineData("{\"Host\":\"smtp.gmail.com\",\"Port\":0,\"UseImplicitTls\":false,\"UserName\":\"u\",\"FromAddress\":\"a@b.com\",\"FromName\":\"X\"}")]
    [InlineData("{\"Host\":\"smtp.gmail.com\",\"Port\":\"587\",\"UseImplicitTls\":false,\"UserName\":\"u\",\"FromAddress\":\"a@b.com\",\"FromName\":\"X\"}")]
    public async Task SmtpSettingsStore_InvalidOrEditedFile_IsIgnored(string json)
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "smtp.json"), json);

        // Act
        SmtpSettings? settings = await CreateSmtpStore().GetAsync();

        // Assert
        Assert.Null(settings);
    }

    [Fact]
    public async Task SmtpSettingsStore_FileDeleted_EmailIsReportedAsNotConfigured()
    {
        // Arrange
        _context.Session.BeginSession(QaSessions.Administrator());
        SmtpSettingsStore store = CreateSmtpStore();
        await store.SaveAsync(new SmtpSettings("smtp.gmail.com", 587, false, "lab@gmail.com", "lab@gmail.com", "Electrónica Lab"), "abcd efgh ijkl mnop");
        var sender = new SmtpEmailSender(store, _context.SecretStore, NullLogger<SmtpEmailSender>.Instance);
        File.Delete(Path.Combine(_directory, "smtp.json"));

        // Act
        bool configured = await sender.IsConfiguredAsync();

        // Assert
        Assert.False(configured);
    }

    [Fact]
    public async Task SmtpSettingsStore_FileLockedByAnotherProcess_ReturnsNull()
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "smtp.json");
        await File.WriteAllTextAsync(path, "{}");
        await using var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        Exception? error = await Record.ExceptionAsync(() => CreateSmtpStore().GetAsync());

        // Assert
        Assert.Null(error);
    }

    [Fact]
    public async Task SmtpSettingsStore_HostEditedOutsideTheApp_IsRejected()
    {
        // Arrange: el administrador guarda la configuración legítima
        _context.Session.BeginSession(QaSessions.Administrator());
        SmtpSettingsStore store = CreateSmtpStore();
        await store.SaveAsync(new SmtpSettings("smtp.gmail.com", 587, false, "lab@gmail.com", "lab@gmail.com", "Electrónica Lab"), "abcd efgh ijkl mnop");
        string path = Path.Combine(_directory, "smtp.json");
        string tampered = (await File.ReadAllTextAsync(path)).Replace("smtp.gmail.com", "smtp.atacante.example", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, tampered);

        // Act
        SmtpSettings? settings = await store.GetAsync();

        // Assert
        Assert.NotEqual("smtp.atacante.example", settings?.Host);
    }

    // ---------- Base de datos manipulada ----------

    [Fact]
    public async Task IsSetupRequired_AdministratorDisabledDirectlyInDatabase_DoesNotReopenSetup()
    {
        // Arrange
        await _context.FirstRun.CreateInitialAdministratorAsync(
            new CreateAccountRequest("jefe", "jefe@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword));
        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            User admin = await db.Users.SingleAsync();
            admin.IsActive = false;
            await db.SaveChangesAsync();
        }

        // Act
        bool setupRequired = await _context.FirstRun.IsSetupRequiredAsync();

        // Assert
        Assert.False(setupRequired);
    }

    [Fact]
    public async Task FirstRun_TwoConcurrentRequests_CreateExactlyOneAdministrator()
    {
        // Act
        Task<AccountCreationResult> first = _context.FirstRun.CreateInitialAdministratorAsync(
            new CreateAccountRequest("jefe1", "jefe1@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword));
        Task<AccountCreationResult> second = _context.FirstRun.CreateInitialAdministratorAsync(
            new CreateAccountRequest("jefe2", "jefe2@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword));
        AccountCreationResult[] results = await Task.WhenAll(first, second);

        // Assert
        Assert.Single(results, result => result.Status == AccountCreationStatus.Success);
        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        Assert.Equal(1, await db.Users.CountAsync(user => user.Role == UserRole.Administrator));
    }

    [Theory]
    [InlineData("José")]
    [InlineData("аdmin")] // la primera "а" es cirílica (suplantación visual)
    [InlineData("ad")]
    [InlineData("usuario con espacio")]
    [InlineData("a'; DROP TABLE Users;--")]
    public async Task FirstRun_UserNameOutsideAllowedCharacters_IsRejected(string userName)
    {
        // Act
        AccountCreationResult result = await _context.FirstRun.CreateInitialAdministratorAsync(
            new CreateAccountRequest(userName, "jefe@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(AccountCreationStatus.ValidationFailed, result.Status);
    }

    // ---------- Auditoría ----------

    [Fact]
    public async Task VerifyChain_LastEntriesDeleted_DetectsTampering()
    {
        // Arrange
        for (int index = 0; index < 5; index++)
        {
            await _context.AuditLog.WriteAsync(new AuditEvent(AuditEventType.LoginFailed, Detail: $"intento={index}"));
        }

        await using (ElectronicaLabDbContext db = _context.Database.CreateDbContext())
        {
            await db.AuditEntries.Where(entry => entry.Id >= 4).ExecuteDeleteAsync();
        }

        // Act
        AuditChainVerification result = await _context.AuditLog.VerifyChainAsync();

        // Assert
        Assert.False(result.IsIntact);
    }

    [Fact]
    public async Task AuditWrite_WhenKeyCannotBeRead_DoesNotThrowToCaller()
    {
        // Arrange
        ISecretStore broken = Substitute.For<ISecretStore>();
        broken.GetOrCreateKeyAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns<byte[]>(_ => throw new InvalidOperationException("DPAPI"));
        using var audit = new Infrastructure.Auditing.HmacAuditLog(_context.Database, broken, _context.Session, _context.Clock, NullLogger<Infrastructure.Auditing.HmacAuditLog>.Instance);

        // Act
        Exception? error = await Record.ExceptionAsync(() => audit.WriteAsync(new AuditEvent(AuditEventType.LoginFailed)));

        // Assert
        Assert.Null(error);
    }

    // ---------- Remitente de desarrollo ----------

    [Fact]
    public void EmailSender_RegisteredImplementation_MatchesBuildConfiguration()
    {
        // Arrange
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:DataDirectory"] = _directory })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Substitute.For<ISessionService>());
        services.AddOptions<MeasurementOptions>();
        services.AddInfrastructure(configuration);
        using ServiceProvider provider = services.BuildServiceProvider();

        // Act
        IEmailSender sender = provider.GetRequiredService<IEmailSender>();
        Type? developmentType = typeof(SmtpEmailSender).Assembly.GetType("ElectronicaLab.Infrastructure.Email.DevelopmentFileEmailSender");

        // Assert
#if DEBUG
        Assert.Equal("DevelopmentFileEmailSender", sender.GetType().Name);
        Assert.NotNull(developmentType);
#else
        Assert.IsType<SmtpEmailSender>(sender);
        Assert.Null(developmentType);
#endif
    }

    // ---------- Criptografía ----------

    [Fact]
    public void Pbkdf2_StoredHashWithAbsurdIterations_IsRejectedWithoutComputing()
    {
        // Arrange
        var hasher = new Pbkdf2PasswordHasher(Options.Create(new SecurityOptions()));
        string salt = Convert.ToBase64String(new byte[16]);
        string hash = Convert.ToBase64String(new byte[32]);
        string tampered = $"PBKDF2-SHA256$v1${int.MaxValue}${salt}${hash}";

        // Act
        PasswordVerificationResult result = hasher.Verify(tampered, "lo-que-sea");

        // Assert
        Assert.Equal(PasswordVerificationResult.Failed, result);
    }

    [Theory]
    [InlineData("PBKDF2-SHA256$v1$600000$AAAA$AAAA")]
    [InlineData("PBKDF2-SHA256$v2$600000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2-SHA256$v1$-5$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("texto-plano")]
    public void Pbkdf2_MalformedOrWeakStoredHash_IsRejected(string stored)
    {
        // Arrange
        var hasher = new Pbkdf2PasswordHasher(Options.Create(new SecurityOptions()));

        // Act / Assert
        Assert.Equal(PasswordVerificationResult.Failed, hasher.Verify(stored, "texto-plano"));
    }

    [Fact]
    public void Pbkdf2_UnicodeAndEmojiPassword_RoundTrips()
    {
        // Arrange
        var hasher = new Pbkdf2PasswordHasher(Options.Create(new SecurityOptions()));
        const string password = "Ñandú cañón 🔒 Ελληνικά ";
        string stored = hasher.Hash(password);

        // Act / Assert
        Assert.Equal(PasswordVerificationResult.Success, hasher.Verify(stored, password));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.Verify(stored, password.Trim()));
    }

    [Theory]
    [InlineData("no-es-base64!!")]
    [InlineData("")]
    [InlineData("AAAA")]
    public void CodeHasher_MalformedStoredHash_ReturnsFalse(string stored)
    {
        // Arrange
        var hasher = new HmacCodeHasher(_context.SecretStore);

        // Act / Assert
        Assert.False(hasher.Verify("12345678", stored));
    }

    [Fact]
    public void SecretCodeGenerator_NumericCodes_KeepLeadingZerosAndUseAllDigits()
    {
        // Arrange
        var generator = new SecretCodeGenerator();
        var firstDigits = new HashSet<char>();

        // Act
        for (int index = 0; index < 3000; index++)
        {
            string code = generator.GenerateNumericCode(8);
            Assert.Equal(8, code.Length);
            Assert.True(code.All(char.IsAsciiDigit));
            firstDigits.Add(code[0]);
        }

        // Assert
        Assert.Equal(10, firstDigits.Count);
    }
}
