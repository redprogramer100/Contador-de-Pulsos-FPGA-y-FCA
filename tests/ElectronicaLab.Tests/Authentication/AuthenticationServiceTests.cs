using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.Authentication;

public sealed class AuthenticationServiceTests : IAsyncLifetime
{
    private IdentityTestContext _context = null!;

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        await _context.AddUserAsync();
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    [Fact]
    public async Task Login_CorrectPassword_ReturnsSuccessAndBeginsSession()
    {
        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest(" ANA ", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.Success, result.Status);
        Assert.Equal("ana", _context.Session.Current?.UserName);
        Assert.Equal(UserRole.Operator, _context.Session.Current?.Role);
    }

    [Fact]
    public async Task Login_WrongPassword_ReturnsInvalidCredentialsWithoutSession()
    {
        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("ana", "contraseña equivocada"));

        // Assert
        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.False(_context.Session.IsAuthenticated);
    }

    [Fact]
    public async Task Login_UnknownUser_ReturnsSameResultAsWrongPasswordAndRunsDummyHash()
    {
        // Act
        LoginResult unknown = await _context.Authentication.LoginAsync(new LoginRequest("noexiste", "lo que sea 123"));
        LoginResult wrong = await _context.Authentication.LoginAsync(new LoginRequest("ana", "lo que sea 123"));

        // Assert
        Assert.Equal(wrong, unknown);
        Assert.Equal(1, _context.Hasher.DummyCalls);
    }

    [Fact]
    public async Task Login_FiveFailures_LocksAccountEvenWithCorrectPassword()
    {
        // Arrange
        for (int attempt = 0; attempt < 4; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        }

        // Act
        LoginResult fifth = await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        LoginResult correctWhileLocked = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.TemporarilyLocked, fifth.Status);
        Assert.Equal(TimeSpan.FromMinutes(1), fifth.RetryAfter);
        Assert.Equal(LoginStatus.TemporarilyLocked, correctWhileLocked.Status);
        Assert.False(_context.Session.IsAuthenticated);
    }

    [Fact]
    public async Task Login_AfterLockoutExpires_CorrectPasswordSucceedsAndResetsCounters()
    {
        // Arrange
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        }

        _context.Clock.Advance(TimeSpan.FromMinutes(1) + TimeSpan.FromSeconds(1));

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.Success, result.Status);
        User user = await _context.GetUserAsync();
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Equal(0, user.LockoutLevel);
        Assert.Null(user.LockoutEndUtc);
    }

    [Fact]
    public async Task Login_SecondConsecutiveLockout_DoublesDuration()
    {
        // Arrange: primer bloqueo (1 min) y expiración sin acceso correcto.
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        }

        _context.Clock.Advance(TimeSpan.FromMinutes(2));
        for (int attempt = 0; attempt < 4; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        }

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));

        // Assert
        Assert.Equal(LoginStatus.TemporarilyLocked, result.Status);
        Assert.Equal(TimeSpan.FromMinutes(2), result.RetryAfter);
    }

    [Fact]
    public async Task Login_UnknownUserFiveFailures_IsLockedExactlyLikeARealAccount()
    {
        // Arrange
        LoginResult? lastUnknown = null;
        LoginResult? lastReal = null;

        // Act
        for (int attempt = 0; attempt < 5; attempt++)
        {
            lastUnknown = await _context.Authentication.LoginAsync(new LoginRequest("fantasma", "mala"));
            lastReal = await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        }

        // Assert: ni el estado ni el tiempo de espera revelan si la cuenta existe.
        Assert.Equal(LoginStatus.TemporarilyLocked, lastUnknown!.Status);
        Assert.Equal(lastReal, lastUnknown);
    }

    [Fact]
    public async Task Login_InactiveAccountWithCorrectPassword_ReturnsGenericInvalidCredentials()
    {
        // Arrange
        await _context.AddUserAsync("luis", "luis@lab.com", isActive: false);

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("luis", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
        Assert.False(_context.Session.IsAuthenticated);
    }

    [Fact]
    public async Task Login_TemporaryPassword_ReturnsPasswordChangeRequired()
    {
        // Arrange
        await _context.AddUserAsync("eva", "eva@lab.com", mustChangePassword: true);

        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest("eva", IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(LoginStatus.PasswordChangeRequired, result.Status);
        Assert.True(_context.Session.IsAuthenticated);
    }

    [Theory]
    [InlineData("", "algo")]
    [InlineData("ana", "")]
    [InlineData("   ", "   ")]
    public async Task Login_EmptyFields_ReturnsInvalidCredentials(string userName, string password)
    {
        // Act
        LoginResult result = await _context.Authentication.LoginAsync(new LoginRequest(userName, password));

        // Assert
        Assert.Equal(LoginStatus.InvalidCredentials, result.Status);
    }

    [Fact]
    public async Task LogoutAsync_EndsSessionAndAuditsIt()
    {
        // Arrange
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Act
        await _context.Authentication.LogoutAsync(SessionEndReason.UserLogout);

        // Assert
        Assert.False(_context.Session.IsAuthenticated);
        var chain = await _context.AuditLog.VerifyChainAsync();
        Assert.True(chain.IsIntact);
        Assert.True(chain.EntriesChecked >= 2);
    }
}
