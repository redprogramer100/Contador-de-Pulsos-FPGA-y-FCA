using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Persistence;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.EntityFrameworkCore;

namespace ElectronicaLab.Tests.Qa;

/// <summary>QA iteración 1: casos límite del restablecimiento por correo y por código de recuperación.</summary>
[Trait("Category", "QA")]
public sealed class PasswordResetHardeningTests : IAsyncLifetime
{
    private IdentityTestContext _context = null!;

    public async Task InitializeAsync() => _context = await IdentityTestContext.CreateAsync();

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private Task<PasswordResetResult> ResetWithAsync(string code, string email = "ana@lab.com") =>
        _context.PasswordReset.ResetWithEmailCodeAsync(
            new EmailCodeResetRequest(email, code, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

    private async Task DeactivateAsync(string userName = "ana")
    {
        await using ElectronicaLabDbContext db = _context.Database.CreateDbContext();
        string normalized = userName.ToUpperInvariant();
        User user = await db.Users.SingleAsync(candidate => candidate.NormalizedUserName == normalized);
        user.IsActive = false;
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("1234 5678")]
    [InlineData("1234-5678")]
    [InlineData(" 12345678 ")]
    public async Task ResetWithEmailCode_CodeWithSpacesOrDash_IsAccepted(string typed)
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");

        // Act
        PasswordResetResult result = await ResetWithAsync(typed);

        // Assert
        Assert.Equal(PasswordResetStatus.Success, result.Status);
    }

    [Fact]
    public async Task RequestEmailCode_EmailWithSpacesAndUpperCase_SendsToRegisteredAccount()
    {
        // Arrange
        await _context.AddUserAsync();

        // Act
        await _context.PasswordReset.RequestEmailCodeAsync("   ANA@LAB.COM  ");
        await _context.Notifier.WhenAllDeliveredAsync();

        // Assert
        await _context.EmailSender.Received(1).SendAsync(Arg.Is<EmailMessage>(message => message.ToAddress == "ana@lab.com"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestEmailCode_DisabledAccount_DoesNotSend()
    {
        // Arrange
        await _context.AddUserAsync(isActive: false);

        // Act
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");
        await _context.Notifier.WhenAllDeliveredAsync();

        // Assert
        await _context.EmailSender.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no-es-un-correo")]
    public async Task RequestEmailCode_InvalidInput_CompletesWithoutThrowingOrSending(string email)
    {
        // Act
        Exception? error = await Record.ExceptionAsync(() => _context.PasswordReset.RequestEmailCodeAsync(email));
        await _context.Notifier.WhenAllDeliveredAsync();

        // Assert
        Assert.Null(error);
        await _context.EmailSender.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Fact]
    public async Task RequestEmailCode_HugeEmail_CompletesWithoutThrowing()
    {
        // Act
        Exception? error = await Record.ExceptionAsync(() => _context.PasswordReset.RequestEmailCodeAsync(new string('a', 10_000) + "@lab.com"));

        // Assert
        Assert.Null(error);
    }

    [Fact]
    public async Task ResetWithEmailCode_NullOrHugeCode_ReturnsGenericInvalid()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");

        // Act
        PasswordResetResult nullCode = await ResetWithAsync(null!);
        PasswordResetResult hugeCode = await ResetWithAsync(new string('9', 10_000));

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, nullCode.Status);
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, hugeCode.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_AccountDisabledAfterCodeWasSent_IsRejected()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");
        await DeactivateAsync();

        // Act
        PasswordResetResult result = await ResetWithAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task ResetWithRecoveryCode_DisabledAccount_IsRejected()
    {
        // Arrange
        IReadOnlyList<string> codes = await _context.AddUserAsync(isActive: false);

        // Act
        PasswordResetResult result = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new RecoveryCodeResetRequest("ana", codes[0], IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_AfterUserChangedPassword_OldCodeIsRejected()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));
        await _context.Accounts.ChangePasswordAsync(new ChangePasswordRequest(IdentityTestContext.StrongPassword, "frase nueva y distinta 99", "frase nueva y distinta 99"));

        // Act
        PasswordResetResult result = await ResetWithAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_Success_RenewsSecurityStampAndClearsMustChange()
    {
        // Arrange
        await _context.AddUserAsync(mustChangePassword: true);
        Guid stampBefore = (await _context.GetUserAsync()).SecurityStamp;
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");

        // Act
        await ResetWithAsync(IdentityTestContext.EmailCode);

        // Assert
        User user = await _context.GetUserAsync();
        Assert.NotEqual(stampBefore, user.SecurityStamp);
        Assert.False(user.MustChangePassword);
        Assert.Equal(0, user.FailedLoginCount);
        Assert.Null(user.LockoutEndUtc);
    }

    [Fact]
    public async Task ResetWithEmailCode_ExactlyAtExpiry_IsRejected()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");
        _context.Clock.Advance(TimeSpan.FromMinutes(_context.ResetOptions.CodeLifetimeMinutes));

        // Act
        PasswordResetResult result = await ResetWithAsync(IdentityTestContext.EmailCode);

        // Assert: el límite es exclusivo (ExpiresUtc > ahora)
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_OneSecondBeforeExpiry_IsAccepted()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");
        _context.Clock.Advance(TimeSpan.FromMinutes(_context.ResetOptions.CodeLifetimeMinutes) - TimeSpan.FromSeconds(1));

        // Act
        PasswordResetResult result = await ResetWithAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.Success, result.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_FourWrongThenCorrect_IsAccepted()
    {
        // Arrange
        await _context.AddUserAsync();
        await _context.PasswordReset.RequestEmailCodeAsync("ana@lab.com");
        for (int attempt = 0; attempt < _context.ResetOptions.MaxCodeAttempts - 1; attempt++)
        {
            await ResetWithAsync("0000000" + attempt);
        }

        // Act
        PasswordResetResult result = await ResetWithAsync(IdentityTestContext.EmailCode);

        // Assert: límite exacto (5 intentos → el quinto puede ser el correcto)
        Assert.Equal(PasswordResetStatus.Success, result.Status);
    }

    [Fact]
    public async Task RegenerateRecoveryCodes_WrongPassword_KeepsOldCodesValid()
    {
        // Arrange
        IReadOnlyList<string> oldCodes = await _context.AddUserAsync();
        await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.StrongPassword));

        // Act
        IReadOnlyList<string> regenerated = await _context.Accounts.RegenerateRecoveryCodesAsync("no-es-la-contraseña");
        PasswordResetResult reset = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new RecoveryCodeResetRequest("ana", oldCodes[0], IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Empty(regenerated);
        Assert.Equal(PasswordResetStatus.Success, reset.Status);
    }

    [Fact]
    public async Task ResetWithRecoveryCode_LowerCaseWithoutDashes_IsAccepted()
    {
        // Arrange
        IReadOnlyList<string> codes = await _context.AddUserAsync();
        string typed = codes[0].Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

        // Act
        PasswordResetResult result = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new RecoveryCodeResetRequest("ana", typed, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Equal(PasswordResetStatus.Success, result.Status);
    }
}
