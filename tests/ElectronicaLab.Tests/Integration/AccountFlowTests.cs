using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.Integration;

[Trait("Category", "Integration")]
public sealed class AccountFlowTests : IAsyncLifetime
{
    private IdentityTestContext _context = null!;

    public async Task InitializeAsync() => _context = await IdentityTestContext.CreateAsync();

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private static CreateAccountRequest AdminRequest(string password = IdentityTestContext.StrongPassword) =>
        new("admin.lab", "admin@lab.com", password, password);

    [Fact]
    public async Task FirstRun_CreatesAdministratorKeysAndRecoveryCodes()
    {
        // Arrange
        bool requiredBefore = await _context.FirstRun.IsSetupRequiredAsync();

        // Act
        AccountCreationResult result = await _context.FirstRun.CreateInitialAdministratorAsync(AdminRequest());

        // Assert
        Assert.True(requiredBefore);
        Assert.Equal(AccountCreationStatus.Success, result.Status);
        Assert.Equal(8, result.RecoveryCodes.Count);
        Assert.False(await _context.FirstRun.IsSetupRequiredAsync());
        Assert.NotNull(await _context.SecretStore.GetAsync(SecretNames.CodeHmacKey));
        User admin = await _context.GetUserAsync("admin.lab");
        Assert.Equal(UserRole.Administrator, admin.Role);
    }

    [Fact]
    public async Task FirstRun_SecondTime_IsRejected()
    {
        // Arrange
        await _context.FirstRun.CreateInitialAdministratorAsync(AdminRequest());

        // Act
        AccountCreationResult second = await _context.FirstRun.CreateInitialAdministratorAsync(new CreateAccountRequest("otro", "otro@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword));

        // Assert
        Assert.Equal(AccountCreationStatus.SetupAlreadyCompleted, second.Status);
    }

    [Theory]
    [InlineData("ab", "admin@lab.com", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword)]
    [InlineData("admin.lab", "no-es-correo", IdentityTestContext.StrongPassword, IdentityTestContext.StrongPassword)]
    [InlineData("admin.lab", "admin@lab.com", "password123", "password123")]
    [InlineData("admin.lab", "admin@lab.com", IdentityTestContext.StrongPassword, "otra distinta larga")]
    public async Task FirstRun_InvalidData_ReturnsValidationErrors(string userName, string email, string password, string confirm)
    {
        // Act
        AccountCreationResult result = await _context.FirstRun.CreateInitialAdministratorAsync(new CreateAccountRequest(userName, email, password, confirm));

        // Assert
        Assert.Equal(AccountCreationStatus.ValidationFailed, result.Status);
        Assert.NotEmpty(result.Errors);
        Assert.Empty(result.RecoveryCodes);
    }

    [Fact]
    public async Task ChangePassword_WithCorrectCurrent_ClearsMustChangeAndAllowsNewLogin()
    {
        // Arrange
        await _context.AddUserAsync("eva", "eva@lab.com", mustChangePassword: true);
        await _context.Authentication.LoginAsync(new LoginRequest("eva", IdentityTestContext.StrongPassword));

        // Act
        PasswordOperationResult result = await _context.Accounts.ChangePasswordAsync(
            new ChangePasswordRequest(IdentityTestContext.StrongPassword, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.True(result.Succeeded, string.Join(" | ", result.Errors));
        Assert.False((await _context.GetUserAsync("eva")).MustChangePassword);
        LoginResult login = await _context.Authentication.LoginAsync(new LoginRequest("eva", IdentityTestContext.NewStrongPassword));
        Assert.Equal(LoginStatus.Success, login.Status);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrent_IsRejected()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Act
        PasswordOperationResult result = await _context.Accounts.ChangePasswordAsync(
            new ChangePasswordRequest("no es la actual", IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task RegenerateRecoveryCodes_InvalidatesPreviousOnes()
    {
        // Arrange
        IReadOnlyList<string> oldCodes = await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
        _context.Generator.GenerateRecoveryCodes(Arg.Any<int>()).Returns(Enumerable.Range(1, 8).Select(i => $"ZZZZ-YYYY-XXXX-{i:D4}").ToList());

        // Act
        IReadOnlyList<string> newCodes = await _context.Accounts.RegenerateRecoveryCodesAsync(IdentityTestContext.StrongPassword);

        // Assert
        Assert.Equal(8, newCodes.Count);
        var oldAttempt = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new ElectronicaLab.Application.PasswordReset.RecoveryCodeResetRequest("ana", oldCodes[0], IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));
        Assert.Equal(ElectronicaLab.Application.PasswordReset.PasswordResetStatus.InvalidOrExpiredCode, oldAttempt.Status);
    }
}
