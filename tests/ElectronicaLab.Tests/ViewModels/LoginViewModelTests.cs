using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.ViewModels;

public sealed class LoginViewModelTests
{
    private readonly IAuthenticationService _authentication = Substitute.For<IAuthenticationService>();
    private readonly IWindowService _windows = Substitute.For<IWindowService>();
    private readonly LoginViewModel _viewModel;

    public LoginViewModelTests()
    {
        IAppInfo appInfo = Substitute.For<IAppInfo>();
        appInfo.CopyrightText.Returns("© 2026 Electrónica Lab");
        _viewModel = new LoginViewModel(_authentication, _windows, appInfo, NullLogger<LoginViewModel>.Instance) { UserName = "ana" };
    }

    private void LoginReturns(LoginResult result) =>
        _authentication.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns(result);

    [Fact]
    public async Task LoginCommand_Success_NavigatesToLoadingAndClearsPassword()
    {
        // Arrange
        LoginReturns(new LoginResult(LoginStatus.Success));
        var password = new FakeSecretInput("secreto largo");

        // Act
        await _viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(password));

        // Assert
        _windows.Received(1).ShowLoading();
        Assert.True(password.WasCleared);
        Assert.Null(_viewModel.ErrorMessage);
        await _authentication.Received(1).LoginAsync(
            Arg.Is<LoginRequest>(request => request.UserName == "ana" && request.Password == "secreto largo"), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task LoginCommand_InvalidCredentials_ShowsGenericMessageAndStays()
    {
        // Arrange
        LoginReturns(new LoginResult(LoginStatus.InvalidCredentials));

        // Act
        await _viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("x")));

        // Assert
        Assert.Equal(LoginViewModel.InvalidCredentialsMessage, _viewModel.ErrorMessage);
        _windows.DidNotReceive().ShowLoading();
        Assert.False(_viewModel.IsBusy);
    }

    [Fact]
    public async Task LoginCommand_Locked_ShowsMinutesToWait()
    {
        // Arrange
        LoginReturns(new LoginResult(LoginStatus.TemporarilyLocked, TimeSpan.FromSeconds(90)));

        // Act
        await _viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("x")));

        // Assert
        Assert.Contains("2 minutos", _viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoginCommand_PasswordChangeRequiredAndCancelled_LogsOutAndExplains()
    {
        // Arrange
        LoginReturns(new LoginResult(LoginStatus.PasswordChangeRequired));
        _windows.ShowChangePasswordDialog(true).Returns(false);

        // Act
        await _viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("temporal")));

        // Assert
        await _authentication.Received(1).LogoutAsync(SessionEndReason.UserLogout, Arg.Any<CancellationToken>());
        _windows.DidNotReceive().ShowLoading();
        Assert.NotNull(_viewModel.ErrorMessage);
    }

    [Fact]
    public async Task LoginCommand_PasswordChangeRequiredAndChanged_ContinuesToLoading()
    {
        // Arrange
        LoginReturns(new LoginResult(LoginStatus.PasswordChangeRequired));
        _windows.ShowChangePasswordDialog(true).Returns(true);

        // Act
        await _viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("temporal")));

        // Assert
        _windows.Received(1).ShowLoading();
    }

    [Fact]
    public async Task LoginCommand_ServiceThrows_ShowsFriendlyMessage()
    {
        // Arrange
        _authentication.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>()).Returns<LoginResult>(_ => throw new InvalidOperationException("BD bloqueada"));

        // Act
        await _viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("x")));

        // Assert
        Assert.Equal(LoginViewModel.UnexpectedErrorMessage, _viewModel.ErrorMessage);
        Assert.DoesNotContain("BD", _viewModel.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("ana", true)]
    public void LoginCommand_CanExecute_RequiresUserName(string userName, bool expected)
    {
        // Act
        _viewModel.UserName = userName;

        // Assert
        Assert.Equal(expected, _viewModel.LoginCommand.CanExecute(FakeSecretInput.Many()));
    }

    [Fact]
    public void ForgotPasswordCommand_OpensResetDialog()
    {
        // Act
        _viewModel.ForgotPasswordCommand.Execute(null);

        // Assert
        _windows.Received(1).ShowPasswordResetDialog();
    }

    [Fact]
    public void CopyrightText_ComesFromAppInfo()
    {
        Assert.Equal("© 2026 Electrónica Lab", _viewModel.CopyrightText);
    }
}
