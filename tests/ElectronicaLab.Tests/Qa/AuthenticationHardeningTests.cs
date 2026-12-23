using System.Collections.Concurrent;
using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Qa;

/// <summary>QA iteración 1: casos límite y de seguridad del inicio de sesión, bloqueo y cambio de contraseña.</summary>
[Trait("Category", "QA")]
public sealed class AuthenticationHardeningTests : IAsyncLifetime
{
    private const string SecretLookingText = "Clave-Secreta-QA-2026!";

    private IdentityTestContext _context = null!;

    public async Task InitializeAsync() => _context = await IdentityTestContext.CreateAsync();

    public async Task DisposeAsync() => await _context.DisposeAsync();

    [Fact]
    public async Task Login_PasswordLongerThanAccepted_ReturnsInvalidRunsDummyAndDoesNotCountFailure()
    {
        // Arrange
        await _context.AddUserAsync();
        string huge = new('x', AuthenticationService.MaxAcceptedPasswordLength + 1);

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("ana", huge));

        // Assert: misma respuesta, coste igualado y sin PBKDF2 sobre una entrada enorme
        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.Equal(1, _context.Hasher.DummyCalls);
        Assert.Equal(0, _context.Hasher.VerifyCalls);
    }

    [Theory]
    [InlineData("  ana  ")]
    [InlineData("ANA")]
    [InlineData("Ana")]
    public async Task Login_UserNameWithSpacesOrDifferentCase_FindsSameAccount(string typed)
    {
        // Arrange
        await _context.AddUserAsync();

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest(typed, IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.Success, result.Status);
    }

    [Fact]
    public async Task Login_WhileLocked_DoesNotRunPasswordVerification()
    {
        // Arrange
        await _context.AddUserAsync();
        for (int attempt = 0; attempt < _context.SecurityOptions.MaxFailedLoginAttempts; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "incorrecta-" + attempt));
        }

        int verifyCallsBefore = _context.Hasher.VerifyCalls;

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.TemporarilyLocked, result.Status);
        Assert.Equal(verifyCallsBefore, _context.Hasher.VerifyCalls);
        Assert.NotNull(result.RetryAfter);
    }

    [Fact]
    public async Task Login_UnknownUserWithSecretLookingName_IsNotWrittenToAudit()
    {
        // Act: alguien escribe su contraseña en el campo de usuario
        await _context.Authentication.LoginAsync(new LoginRequest(SecretLookingText, "lo-que-sea"));

        // Assert
        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        List<AuditEntry> entries = await db.AuditEntries.ToListAsync();
        Assert.NotEmpty(entries);
        Assert.All(entries, entry =>
        {
            Assert.DoesNotContain(SecretLookingText, entry.UserName ?? string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain(SecretLookingText, entry.Detail ?? string.Empty, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task AuthenticationAndReset_FullFlow_NeverLogPasswordsCodesOrEmails()
    {
        // Arrange: servicios reales con un logger que captura todo
        var sink = new ConcurrentQueue<string>();
        await _context.AddUserAsync();
        var authentication = new AuthenticationService(
            _context.UnitOfWorkFactory, _context.Hasher, _context.Session, _context.AuditLog, _context.Clock, new UnknownUserLockoutTracker(),
            Options.Create(_context.SecurityOptions), new CapturingLogger<AuthenticationService>(sink));
        var notifier = new Application.Email.SecurityEmailNotifier(_context.EmailSender, _context.Clock, new CapturingLogger<Application.Email.SecurityEmailNotifier>(sink));
        var reset = new PasswordResetService(
            _context.UnitOfWorkFactory, _context.Hasher, _context.CodeHasher, _context.Generator, _context.EmailSender, _context.AuditLog,
            _context.Validator, notifier, new ResetAttemptLimiter(_context.Clock), _context.Clock, Options.Create(_context.ResetOptions),
            new CapturingLogger<PasswordResetService>(sink))
        {
            MinimumRequestDuration = TimeSpan.Zero,
        };

        // Act
        await authentication.LoginAsync(new LoginRequest("ana", SecretLookingText));
        await authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
        await authentication.LoginAsync(new LoginRequest("nadie", SecretLookingText));
        await reset.RequestEmailCodeAsync("ana@lab.com");
        await reset.ResetWithEmailCodeAsync(new EmailCodeResetRequest("ana@lab.com", "00000001", SecretLookingText, SecretLookingText));
        await reset.ResetWithEmailCodeAsync(new EmailCodeResetRequest("ana@lab.com", IdentityTestContext.EmailCode, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));
        await notifier.WhenAllDeliveredAsync();

        // Assert
        Assert.NotEmpty(sink);
        foreach (string line in sink)
        {
            Assert.DoesNotContain(SecretLookingText, line, StringComparison.Ordinal);
            Assert.DoesNotContain(IdentityTestContext.StrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(IdentityTestContext.NewStrongPassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(IdentityTestContext.EmailCode, line, StringComparison.Ordinal);
            Assert.DoesNotContain("ana@lab.com", line, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void SensitiveRequests_ToString_DoNotRevealSecrets()
    {
        // Arrange
        object[] requests =
        [
            new LoginRequest("ana", SecretLookingText),
            new CreateAccountRequest("ana", "ana@lab.com", SecretLookingText, SecretLookingText),
            new ChangePasswordRequest(SecretLookingText, SecretLookingText, SecretLookingText),
            new EmailCodeResetRequest("ana@lab.com", "12345678", SecretLookingText, SecretLookingText),
            new RecoveryCodeResetRequest("ana", "AAAA-BBBB-CCCC-DDDD", SecretLookingText, SecretLookingText),
            new Application.Email.EmailMessage("ana@lab.com", "ana", "Asunto", "Tu código es 12345678"),
        ];

        // Act / Assert
        foreach (object request in requests)
        {
            string text = request.ToString() ?? string.Empty;
            Assert.DoesNotContain(SecretLookingText, text, StringComparison.Ordinal);
            Assert.DoesNotContain("12345678", text, StringComparison.Ordinal);
            Assert.DoesNotContain("AAAA-BBBB", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void LockoutPolicy_ExtremeLevel_IsCappedWithoutOverflow()
    {
        // Arrange
        var options = new SecurityOptions();

        // Act
        TimeSpan duration = LockoutPolicy.CalculateDuration(int.MaxValue, options);
        TimeSpan negative = LockoutPolicy.CalculateDuration(int.MinValue, options);

        // Assert
        Assert.Equal(TimeSpan.FromMinutes(options.LockoutMaxMinutes), duration);
        Assert.Equal(TimeSpan.FromMinutes(options.LockoutBaseMinutes), negative);
    }

    [Fact]
    public void UnknownUserTracker_ManyDistinctNames_StaysBounded()
    {
        // Arrange
        var tracker = new UnknownUserLockoutTracker();
        var options = new SecurityOptions();
        var now = DateTimeOffset.UnixEpoch;

        // Act
        for (int index = 0; index < UnknownUserLockoutTracker.MaxTrackedNames * 3; index++)
        {
            tracker.RegisterFailure("NOMBRE-" + index, now, options);
        }

        // Assert: el último sigue contando y no hay crecimiento sin límite (no hay acceso directo al tamaño: se comprueba el más antiguo)
        Assert.Equal(1, tracker.Get("NOMBRE-" + ((UnknownUserLockoutTracker.MaxTrackedNames * 3) - 1)).FailedCount);
        Assert.Equal(0, tracker.Get("NOMBRE-0").FailedCount);
    }

    [Fact]
    public async Task Login_AfterAppRestart_LockedRealAndUnknownUsersAnswerTheSame()
    {
        // Arrange: bloquear una cuenta real y un nombre inexistente
        await _context.AddUserAsync();
        for (int attempt = 0; attempt < _context.SecurityOptions.MaxFailedLoginAttempts; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala-" + attempt));
            await _context.Authentication.LoginAsync(new LoginRequest("fantasma", "mala-" + attempt));
        }

        // "Reinicio": nueva instancia del servicio con un contador en memoria vacío
        var restarted = new AuthenticationService(
            _context.UnitOfWorkFactory, _context.Hasher, _context.Session, _context.AuditLog, _context.Clock, new UnknownUserLockoutTracker(),
            Options.Create(_context.SecurityOptions), NullLogger<AuthenticationService>.Instance);

        // Act
        LoginResult real = await restarted.LoginAsync(new LoginRequest("ana", "otra-mala"));
        LoginResult unknown = await restarted.LoginAsync(new LoginRequest("fantasma", "otra-mala"));

        // Assert
        Assert.Equal(real.Status, unknown.Status);
    }

    [Fact]
    public async Task ChangePassword_ManyWrongCurrentPasswords_IsThrottledLikeLogin()
    {
        // Arrange: sesión abierta (p. ej. un PC desatendido)
        await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
        for (int attempt = 0; attempt < 10; attempt++)
        {
            await _context.Accounts.ChangePasswordAsync(new ChangePasswordRequest("adivinanza-" + attempt, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));
        }

        // Act: tras 10 intentos fallidos, el acierto debería estar frenado
        PasswordOperationResult result = await _context.Accounts.ChangePasswordAsync(
            new ChangePasswordRequest(IdentityTestContext.StrongPassword, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.False(result.Succeeded);
    }
}
