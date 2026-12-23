using ElectronicaLab.Application.Accounts;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Hardening;

/// <summary>Correcciones QA-008, QA-009, QA-011 y QA-013 en ViewModels.</summary>
public sealed class UiHardeningTests
{
    private static LoginViewModel CreateLogin(IAuthenticationService authentication)
    {
        IAppInfo appInfo = Substitute.For<IAppInfo>();
        appInfo.VersionText.Returns("Versión 0.1.0");
        return new LoginViewModel(authentication, Substitute.For<IWindowService>(), appInfo, NullLogger<LoginViewModel>.Instance) { UserName = "ana" };
    }

    [Fact]
    public async Task Login_Locked_SetsIsLockedOutAndClearsItOnNextAttempt()
    {
        // Arrange
        IAuthenticationService authentication = Substitute.For<IAuthenticationService>();
        authentication.LoginAsync(Arg.Any<LoginRequest>(), Arg.Any<CancellationToken>())
            .Returns(new LoginResult(LoginStatus.TemporarilyLocked, TimeSpan.FromMinutes(1)), new LoginResult(LoginStatus.InvalidCredentials));
        LoginViewModel viewModel = CreateLogin(authentication);

        // Act
        await viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("x")));
        bool lockedAfterFirst = viewModel.IsLockedOut;
        await viewModel.LoginCommand.ExecuteAsync(FakeSecretInput.Many(new FakeSecretInput("x")));

        // Assert
        Assert.True(lockedAfterFirst);
        Assert.False(viewModel.IsLockedOut);
        Assert.Equal("Versión 0.1.0", viewModel.VersionText);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("corta", 1)]
    [InlineData("caballo correcto", 3)]
    [InlineData("caballo correcto bateria grapa", 4)]
    [InlineData("medidor-ibp", 2)]
    public void FirstRun_PasswordStrengthLevel_FollowsPolicyAndLength(string password, int expectedLevel)
    {
        // Arrange
        var viewModel = new FirstRunSetupViewModel(
            Substitute.For<IFirstRunSetupService>(), new PasswordPolicy(Options.Create(new SecurityOptions())),
            Substitute.For<IWindowService>(), Substitute.For<IDialogService>(), NullLogger<FirstRunSetupViewModel>.Instance);

        // Act
        viewModel.EvaluatePasswordStrengthCommand.Execute(new FakeSecretInput(password));

        // Assert
        Assert.Equal(expectedLevel, viewModel.PasswordStrengthLevel);
    }

    [Theory]
    [InlineData(true, "Cancelar", true)]
    [InlineData(true, null, false)]
    [InlineData(false, "Cancelar", false)]
    public void MessageDialog_IsDestructive_OnlyWithASafeAlternative(bool requested, string? cancelText, bool expected)
    {
        Assert.Equal(expected, new MessageDialogViewModel("T", "M", DialogKind.Warning, "Borrar", cancelText, requested).IsDestructive);
    }

    [Fact]
    public void RecoveryCodes_CopyFails_TellsUserToSaveOrPrint()
    {
        // Arrange
        IClipboardService clipboard = Substitute.For<IClipboardService>();
        clipboard.SetText(Arg.Any<string>()).Returns(false);
        var viewModel = new RecoveryCodesViewModel(clipboard, Substitute.For<IFileDialogService>(), Substitute.For<IPrintService>());
        viewModel.Load(["AAAA-BBBB-CCCC-DDDD"]);

        // Act
        viewModel.CopyCommand.Execute(null);
        viewModel.ClearCopiedCodes();

        // Assert
        Assert.Contains("Guardar", viewModel.InfoMessage, StringComparison.Ordinal);
        clipboard.DidNotReceiveWithAnyArgs().ClearIfContains(default!);
    }

    [Fact]
    public void RecoveryCodes_ClosedAfterCopy_ClearsClipboard()
    {
        // Arrange
        IClipboardService clipboard = Substitute.For<IClipboardService>();
        clipboard.SetText(Arg.Any<string>()).Returns(true);
        var viewModel = new RecoveryCodesViewModel(clipboard, Substitute.For<IFileDialogService>(), Substitute.For<IPrintService>());
        viewModel.Load(["AAAA-BBBB-CCCC-DDDD"]);
        viewModel.CopyCommand.Execute(null);

        // Act (cierre con la X: WindowService llama a ClearCopiedCodes)
        viewModel.ClearCopiedCodes();

        // Assert
        clipboard.Received(1).ClearIfContains(Arg.Is<string>(text => text.Contains("AAAA-BBBB-CCCC-DDDD", StringComparison.Ordinal)));
    }
}
