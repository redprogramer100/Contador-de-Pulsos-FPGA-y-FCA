using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Email;
using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.PasswordReset;

public sealed class PasswordResetServiceTests : IAsyncLifetime
{
    private const string Email = "ana@lab.com";
    private IdentityTestContext _context = null!;
    private IReadOnlyList<string> _recoveryCodes = [];

    public async Task InitializeAsync()
    {
        _context = await IdentityTestContext.CreateAsync();
        _recoveryCodes = await _context.AddUserAsync();
    }

    public async Task DisposeAsync() => await _context.DisposeAsync();

    private Task<PasswordResetResult> ConfirmAsync(string code, string password = IdentityTestContext.NewStrongPassword) =>
        _context.PasswordReset.ResetWithEmailCodeAsync(new EmailCodeResetRequest(Email, code, password, password));

    private async Task<int> SentEmailCountAsync()
    {
        await _context.Notifier.WhenAllDeliveredAsync();
        return _context.EmailSender.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IEmailSender.SendAsync));
    }

    [Fact]
    public async Task RequestEmailCode_KnownEmail_SendsCodeByEmail()
    {
        // Act
        await _context.PasswordReset.RequestEmailCodeAsync(" ANA@LAB.COM ");

        // Assert
        await _context.Notifier.WhenAllDeliveredAsync();
        await _context.EmailSender.Received(1).SendAsync(
            Arg.Is<EmailMessage>(message => message.ToAddress == Email && message.PlainTextBody.Contains(IdentityTestContext.EmailCode, StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RequestEmailCode_UnknownEmail_CompletesNormallyWithoutSending()
    {
        // Act
        Exception? error = await Record.ExceptionAsync(() => _context.PasswordReset.RequestEmailCodeAsync("nadie@lab.com"));

        // Assert
        Assert.Null(error);
        Assert.Equal(0, await SentEmailCountAsync());
    }

    [Fact]
    public async Task RequestEmailCode_KnownAndUnknown_TakeTheSameMinimumTime()
    {
        // Arrange: reloj que avanza solo con las esperas (tiempo virtual).
        _context.Clock.AutoAdvanceTimers = true;
        _context.PasswordReset.MinimumRequestDuration = TimeSpan.FromSeconds(1.5);

        // Act
        long start = _context.Clock.GetTimestamp();
        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        TimeSpan known = _context.Clock.GetElapsedTime(start);
        start = _context.Clock.GetTimestamp();
        await _context.PasswordReset.RequestEmailCodeAsync("nadie@lab.com");
        TimeSpan unknown = _context.Clock.GetElapsedTime(start);

        // Assert
        Assert.Equal(TimeSpan.FromSeconds(1.5), known);
        Assert.Equal(known, unknown);
    }

    [Fact]
    public async Task ResetWithEmailCode_ValidCode_ChangesPasswordAndAllowsLogin()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Act
        PasswordResetResult result = await ConfirmAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.Success, result.Status);
        LoginResult login = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.NewStrongPassword));
        Assert.Equal(LoginStatus.Success, login.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_Success_SendsPasswordChangedNotice()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Act
        await ConfirmAsync(IdentityTestContext.EmailCode);

        // Assert
        await _context.Notifier.WhenAllDeliveredAsync();
        await _context.EmailSender.Received(1).SendAsync(
            Arg.Is<EmailMessage>(message => message.Subject.Contains("cambió", StringComparison.Ordinal)),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResetWithEmailCode_AfterExpiry_IsRejected()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        _context.Clock.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));

        // Act
        PasswordResetResult result = await ConfirmAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_UsedTwice_SecondUseIsRejected()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        await ConfirmAsync(IdentityTestContext.EmailCode);

        // Act
        PasswordResetResult second = await ConfirmAsync(IdentityTestContext.EmailCode, "una tercera frase bastante larga");

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, second.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_AfterMaxWrongAttempts_CorrectCodeIsRejected()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        for (int attempt = 0; attempt < _context.ResetOptions.MaxCodeAttempts; attempt++)
        {
            await ConfirmAsync("00000000");
        }

        // Act
        PasswordResetResult result = await ConfirmAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task RequestEmailCode_WithinCooldown_DoesNotSendASecondCode()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        _context.Clock.Advance(TimeSpan.FromSeconds(30));

        // Act
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Assert
        Assert.Equal(1, await SentEmailCountAsync());
    }

    [Fact]
    public async Task RequestEmailCode_MoreThanHourlyLimit_StopsSending()
    {
        // Act: 4 solicitudes respetando la espera de 60 s, todas dentro de la misma hora.
        for (int request = 0; request < 4; request++)
        {
            await _context.PasswordReset.RequestEmailCodeAsync(Email);
            _context.Clock.Advance(TimeSpan.FromSeconds(61));
        }

        // Assert
        Assert.Equal(_context.ResetOptions.MaxRequestsPerHour, await SentEmailCountAsync());
    }

    [Fact]
    public async Task RequestEmailCode_NewCode_InvalidatesThePreviousOne()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        _context.Clock.Advance(TimeSpan.FromSeconds(61));
        _context.Generator.GenerateNumericCode(Arg.Any<int>()).Returns("87654321");
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Act
        PasswordResetResult oldCode = await ConfirmAsync(IdentityTestContext.EmailCode);
        PasswordResetResult newCode = await ConfirmAsync("87654321");

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, oldCode.Status);
        Assert.Equal(PasswordResetStatus.Success, newCode.Status);
    }

    [Fact]
    public async Task ResetWithEmailCode_UnknownEmail_ReturnsSameAnswerAsWrongCode()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Act
        PasswordResetResult unknown = await _context.PasswordReset.ResetWithEmailCodeAsync(
            new EmailCodeResetRequest("nadie@lab.com", IdentityTestContext.EmailCode, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));
        PasswordResetResult wrong = await ConfirmAsync("11111111");

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, unknown.Status);
        Assert.Equal(wrong.Status, unknown.Status);
        Assert.Equal(wrong.Errors, unknown.Errors);
    }

    [Fact]
    public async Task ResetWithEmailCode_WrongCodeAndWeakPassword_DoesNotRevealPolicyErrors()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Act
        PasswordResetResult result = await ConfirmAsync("99999999", "corta");

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public async Task ResetWithEmailCode_ValidCodeAndWeakPassword_RejectsPasswordAndKeepsCode()
    {
        // Arrange
        await _context.PasswordReset.RequestEmailCodeAsync(Email);

        // Act
        PasswordResetResult weak = await ConfirmAsync(IdentityTestContext.EmailCode, "corta");
        PasswordResetResult retry = await ConfirmAsync(IdentityTestContext.EmailCode);

        // Assert
        Assert.Equal(PasswordResetStatus.PasswordRejected, weak.Status);
        Assert.NotEmpty(weak.Errors);
        Assert.Equal(PasswordResetStatus.Success, retry.Status);
    }

    [Fact]
    public async Task ResetWithRecoveryCode_ValidCode_SucceedsAndReportsRemaining()
    {
        // Arrange: se escribe en minúsculas y sin guiones.
        string typed = _recoveryCodes[0].Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();

        // Act
        PasswordResetResult result = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new RecoveryCodeResetRequest("ana", typed, IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Equal(PasswordResetStatus.Success, result.Status);
        Assert.Equal(_recoveryCodes.Count - 1, result.RemainingRecoveryCodes);
    }

    [Fact]
    public async Task ResetWithRecoveryCode_SameCodeTwice_SecondUseIsRejected()
    {
        // Arrange
        var request = new RecoveryCodeResetRequest("ana", _recoveryCodes[1], IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword);
        await _context.PasswordReset.ResetWithRecoveryCodeAsync(request);

        // Act
        PasswordResetResult second = await _context.PasswordReset.ResetWithRecoveryCodeAsync(request with { NewPassword = "frase distinta muy larga", ConfirmPassword = "frase distinta muy larga" });

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, second.Status);
    }

    [Fact]
    public async Task ResetWithRecoveryCode_UnknownUser_ReturnsGenericInvalid()
    {
        // Act
        PasswordResetResult result = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new RecoveryCodeResetRequest("nadie", _recoveryCodes[0], IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Equal(PasswordResetStatus.InvalidOrExpiredCode, result.Status);
    }

    [Fact]
    public async Task Confirm_TooManyFailuresFromThisComputer_ReturnsTooManyAttempts()
    {
        // Arrange
        for (int attempt = 0; attempt < ResetAttemptLimiter.MaxFailuresPerWindow; attempt++)
        {
            await _context.PasswordReset.ResetWithRecoveryCodeAsync(
                new RecoveryCodeResetRequest("ana", "ZZZZ-ZZZZ-ZZZZ-ZZZZ", IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));
        }

        // Act
        PasswordResetResult result = await _context.PasswordReset.ResetWithRecoveryCodeAsync(
            new RecoveryCodeResetRequest("ana", _recoveryCodes[0], IdentityTestContext.NewStrongPassword, IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Equal(PasswordResetStatus.TooManyAttempts, result.Status);
    }

    [Fact]
    public async Task Reset_UnlocksAccountLockedByFailedLogins()
    {
        // Arrange
        for (int attempt = 0; attempt < 5; attempt++)
        {
            await _context.Authentication.LoginAsync(new LoginRequest("ana", "mala"));
        }

        await _context.PasswordReset.RequestEmailCodeAsync(Email);
        await ConfirmAsync(IdentityTestContext.EmailCode);

        // Act
        LoginResult login = await _context.Authentication.LoginAsync(new LoginRequest("ana", IdentityTestContext.NewStrongPassword));

        // Assert
        Assert.Equal(LoginStatus.Success, login.Status);
    }
}
