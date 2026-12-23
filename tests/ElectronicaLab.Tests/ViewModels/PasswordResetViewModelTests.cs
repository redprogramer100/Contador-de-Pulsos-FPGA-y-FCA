using ElectronicaLab.Application.PasswordReset;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.ViewModels;

public sealed class PasswordResetViewModelTests
{
    private readonly IPasswordResetService _service = Substitute.For<IPasswordResetService>();
    private readonly PasswordResetViewModel _viewModel;

    public PasswordResetViewModelTests()
    {
        _service.IsEmailResetAvailableAsync(Arg.Any<CancellationToken>()).Returns(true);
        _viewModel = new PasswordResetViewModel(_service, NullLogger<PasswordResetViewModel>.Instance);
    }

    [Fact]
    public async Task Initialize_EmailNotConfigured_StartsWithRecoveryCode()
    {
        // Arrange
        _service.IsEmailResetAvailableAsync(Arg.Any<CancellationToken>()).Returns(false);

        // Act
        await _viewModel.InitializeCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(PasswordResetStep.RecoveryCode, _viewModel.Step);
        Assert.False(_viewModel.IsEmailAvailable);
    }

    [Fact]
    public async Task SendCode_ValidEmail_MovesToCodeStepWithGenericMessage()
    {
        // Arrange
        await _viewModel.InitializeCommand.ExecuteAsync(null);
        _viewModel.Email = "ana@lab.com";

        // Act
        await _viewModel.SendCodeCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(PasswordResetStep.EnterCode, _viewModel.Step);
        Assert.Equal(PasswordResetViewModel.CodeRequestedMessage, _viewModel.InfoMessage);
        await _service.Received(1).RequestEmailCodeAsync("ana@lab.com", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SendCode_InvalidEmail_ShowsErrorWithoutCallingService()
    {
        // Arrange
        _viewModel.Email = "no-es-correo";

        // Act
        await _viewModel.SendCodeCommand.ExecuteAsync(null);

        // Assert
        Assert.NotEmpty(_viewModel.ErrorMessages);
        await _service.DidNotReceive().RequestEmailCodeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ConfirmCode_Invalid_ShowsSingleGenericMessage()
    {
        // Arrange
        _viewModel.Email = "ana@lab.com";
        _viewModel.Code = "12345678";
        _service.ResetWithEmailCodeAsync(Arg.Any<EmailCodeResetRequest>(), Arg.Any<CancellationToken>())
            .Returns(new PasswordResetResult(PasswordResetStatus.InvalidOrExpiredCode, []));

        // Act
        await _viewModel.ConfirmCodeCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("a"), new FakeSecretInput("a")));

        // Assert
        Assert.Equal(PasswordResetViewModel.InvalidCodeMessage, Assert.Single(_viewModel.ErrorMessages));
    }

    [Fact]
    public async Task ConfirmRecoveryCode_Success_GoesToDoneAndWarnsWhenFewCodesLeft()
    {
        // Arrange
        _viewModel.UserName = "ana";
        _viewModel.RecoveryCode = "AAAA-BBBB-CCCC-DDDD";
        _service.ResetWithRecoveryCodeAsync(Arg.Any<RecoveryCodeResetRequest>(), Arg.Any<CancellationToken>())
            .Returns(new PasswordResetResult(PasswordResetStatus.Success, [], 1));
        var newPassword = new FakeSecretInput("frase nueva muy larga");

        // Act
        await _viewModel.ConfirmRecoveryCodeCommand.ExecuteAsync(FakeSecretInput.Many(newPassword, new FakeSecretInput("frase nueva muy larga")));

        // Assert
        Assert.Equal(PasswordResetStep.Done, _viewModel.Step);
        Assert.Contains("1 códigos", _viewModel.InfoMessage, StringComparison.Ordinal);
        Assert.True(newPassword.WasCleared);
        Assert.Empty(_viewModel.RecoveryCode);
    }

    [Fact]
    public void Cancel_RaisesCloseRequested()
    {
        // Arrange
        bool? result = null;
        _viewModel.CloseRequested += (_, e) => result = e.Result;

        // Act
        _viewModel.CancelCommand.Execute(null);

        // Assert
        Assert.False(result);
    }
}
