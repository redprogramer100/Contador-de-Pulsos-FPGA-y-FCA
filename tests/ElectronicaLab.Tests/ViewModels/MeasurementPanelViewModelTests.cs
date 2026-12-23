using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Tests.Wizard;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.ViewModels;

/// <summary>Ventana principal: barra lateral (cuenta, equipos, cierre de sesión) alrededor del asistente.</summary>
public sealed class MeasurementPanelViewModelTests : IDisposable
{
    private readonly ISessionService _session = Substitute.For<ISessionService>();
    private readonly IAuthenticationService _authentication = Substitute.For<IAuthenticationService>();
    private readonly IWindowService _windows = Substitute.For<IWindowService>();
    private readonly StartupWarningsStore _warnings = new();
    private readonly WizardTestContext _context;

    public MeasurementPanelViewModelTests()
    {
        _session.Current.Returns(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Administrator, DateTimeOffset.UnixEpoch));
        _context = new WizardTestContext(session: _session);
    }

    public void Dispose() => _context.Dispose();

    private MeasurementPanelViewModel CreateViewModel()
    {
        IAppInfo appInfo = Substitute.For<IAppInfo>();
        appInfo.CopyrightText.Returns("© 2026 Electrónica Lab");
        return new MeasurementPanelViewModel(
            _session, _authentication, _windows, _context.Dialogs, _warnings, appInfo, _context.CreateWizard(), NullLogger<MeasurementPanelViewModel>.Instance);
    }

    [Fact]
    public void Constructor_ShowsUserRoleAndStartsOnStepOne()
    {
        // Act
        MeasurementPanelViewModel viewModel = CreateViewModel();

        // Assert
        Assert.Equal("ana", viewModel.CurrentUserName);
        Assert.True(viewModel.IsAdministrator);
        Assert.Equal("Administrador", viewModel.CurrentRoleText);
        Assert.Equal("© 2026 Electrónica Lab", viewModel.CopyrightText);
        Assert.Equal(1, viewModel.Wizard.CurrentStep);
        Assert.IsType<AcquisitionPageViewModel>(viewModel.Wizard.CurrentPage);
    }

    [Fact]
    public void OpenSmtpSettings_OnlyForAdministrators()
    {
        // Arrange
        _session.Current.Returns(new UserSession(Guid.NewGuid(), "op", "op@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch));
        MeasurementPanelViewModel viewModel = CreateViewModel();

        // Act
        viewModel.OpenSmtpSettingsCommand.Execute(null);

        // Assert
        Assert.False(viewModel.IsAdministrator);
        _windows.DidNotReceive().ShowSmtpSettingsDialog();
    }

    [Fact]
    public async Task OpenFca3100Connection_OpensDialogAndReloadsTheCard()
    {
        // Arrange
        MeasurementPanelViewModel viewModel = CreateViewModel();

        // Act
        await viewModel.OpenFca3100ConnectionCommand.ExecuteAsync(null);

        // Assert
        _context.Windows.Received(1).ShowFca3100ConnectionDialog();
    }

    [Fact]
    public async Task LogoutCommand_NotMeasuring_LogsOutAndShowsLogin()
    {
        // Arrange
        MeasurementPanelViewModel viewModel = CreateViewModel();

        // Act
        await viewModel.LogoutCommand.ExecuteAsync(null);

        // Assert
        _context.Dialogs.DidNotReceiveWithAnyArgs().Confirm(default!, default!, default!, default!, default);
        await _authentication.Received(1).LogoutAsync(SessionEndReason.UserLogout, Arg.Any<CancellationToken>());
        _windows.Received(1).ShowLogin();
    }

    [Fact]
    public async Task LogoutCommand_WhileMeasuringAndUserCancels_KeepsMeasuring()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer, session: _session);
        context.Dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);
        context.FillValidSettings(rows: 1);
        var viewModel = new MeasurementPanelViewModel(
            _session, _authentication, _windows, context.Dialogs, _warnings, Substitute.For<IAppInfo>(), context.CreateWizard(), NullLogger<MeasurementPanelViewModel>.Instance);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(1);

        // Act
        await viewModel.LogoutCommand.ExecuteAsync(null);

        // Assert
        Assert.True(viewModel.Wizard.IsMeasuring);
        await _authentication.DidNotReceiveWithAnyArgs().LogoutAsync(default, default);
        context.Page.StopCommand.Execute(null);
        await measuring;
    }

    [Fact]
    public async Task LogoutCommand_WhileMeasuringAndConfirmed_StopsDiscardsRowAndLogsOut()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer, session: _session);
        context.FillValidSettings(rows: 1);
        var viewModel = new MeasurementPanelViewModel(
            _session, _authentication, _windows, context.Dialogs, _warnings, Substitute.For<IAppInfo>(), context.CreateWizard(), NullLogger<MeasurementPanelViewModel>.Instance);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(1);

        // Act
        await viewModel.LogoutCommand.ExecuteAsync(null);
        await measuring;

        // Assert
        Assert.False(viewModel.Wizard.IsMeasuring);
        Assert.Equal(SeriesRowStatus.Pending, context.Page.Rows[0].Status);
        await _authentication.Received(1).LogoutAsync(SessionEndReason.UserLogout, Arg.Any<CancellationToken>());
        _windows.Received(1).ShowLogin();
    }

    [Fact]
    public void Warnings_FromStartup_AreShown()
    {
        // Arrange
        _warnings.Warnings = ["Verificando el registro de auditoría…"];

        // Act
        MeasurementPanelViewModel viewModel = CreateViewModel();

        // Assert
        Assert.True(viewModel.HasWarning);
        Assert.Contains("auditoría", viewModel.WarningText, StringComparison.Ordinal);
    }
}
