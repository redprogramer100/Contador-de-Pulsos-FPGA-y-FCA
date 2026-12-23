using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>
/// Auditoría de la configuración del FPGA (<see cref="InstrumentSettingsAudit"/>: ppm, tolerancia y puerto) y panel
/// «Conexión contador FPGA» (<see cref="FpgaConnectionViewModel"/>) con un cliente sustituto (no se abre ningún puerto).
/// </summary>
public sealed class FpgaSettingsAuditAndPanelTests
{
    private readonly ISessionService _session = Substitute.For<ISessionService>();
    private readonly IAuditLog _auditLog = Substitute.For<IAuditLog>();

    public FpgaSettingsAuditAndPanelTests()
    {
        _session.Current.Returns(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch));
    }

    // ---------- Auditoría ----------

    [Fact]
    public async Task FpgaSettingsChanged_PpmChange_WritesBeforeAndAfter()
    {
        var audit = new InstrumentSettingsAudit(_session, _auditLog);

        bool written = await audit.FpgaSettingsChangedAsync(FpgaCounterSettings.Default, FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = 16 });

        Assert.True(written);
        await _auditLog.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.EventType == AuditEventType.InstrumentSettingsChanged && entry.Detail == "contador=FPGA; ppm=0->16" && entry.UserName == "ana"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FpgaSettingsChanged_ToleranceAndPort_AreAudited()
    {
        var audit = new InstrumentSettingsAudit(_session, _auditLog);

        await audit.FpgaSettingsChangedAsync(
            FpgaCounterSettings.Default with { LastPortName = "COM5" },
            FpgaCounterSettings.Default with { ValidationTolerancePpm = 20, LastPortName = "COM7" });

        await _auditLog.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.Detail == "contador=FPGA; tolerancia-ppm=50->20; puerto=COM5->COM7"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task FpgaSettingsChanged_NothingRelevantChanged_WritesNothing()
    {
        var audit = new InstrumentSettingsAudit(_session, _auditLog);

        bool written = await audit.FpgaSettingsChangedAsync(FpgaCounterSettings.Default, FpgaCounterSettings.Default with { FrequencyGateMilliseconds = 2000 });

        Assert.False(written);
        await _auditLog.DidNotReceiveWithAnyArgs().WriteAsync(default!, default);
    }

    // ---------- Panel ----------

    [Fact]
    public async Task RefreshPorts_NeverOffersTheCncPort()
    {
        (FpgaConnectionViewModel panel, IFpgaCounterClient client, _, _) = CreatePanel();
        client.FindPortsAsync(default).ReturnsForAnyArgs(
        [
            new SerialPortCandidate("COM11", "CNC", false),
            new SerialPortCandidate("COM7", "USB Serial Port (FT232R)", true),
        ]);

        await panel.RefreshPortsCommand.ExecuteAsync(null);

        Assert.Equal(["COM7"], panel.Ports.Select(port => port.PortName));
        Assert.Equal("COM7", panel.SelectedPort!.PortName);
    }

    [Fact]
    public async Task SaveSettings_ChangedPpm_SavesAppliesAndAudits()
    {
        (FpgaConnectionViewModel panel, IFpgaCounterClient client, IFpgaCounterSettingsStore store, IInstrumentSettingsAudit audit) = CreatePanel(connected: true);
        await panel.LoadCommand.ExecuteAsync(null);
        panel.CorrectionPpmText = "-16";

        await panel.SaveSettingsCommand.ExecuteAsync(null);

        Assert.Null(panel.ErrorMessage);
        await client.Received(1).ApplySettingsAsync(Arg.Is<FpgaCounterSettings>(settings => settings.TimeBaseCorrectionPpm == -16), Arg.Any<CancellationToken>());
        await store.Received(1).SaveAsync(Arg.Is<FpgaCounterSettings>(settings => settings.TimeBaseCorrectionPpm == -16), Arg.Any<CancellationToken>());
        await audit.Received(1).FpgaSettingsChangedAsync(
            Arg.Is<FpgaCounterSettings?>(previous => previous!.TimeBaseCorrectionPpm == 0),
            Arg.Is<FpgaCounterSettings>(current => current.TimeBaseCorrectionPpm == -16),
            Arg.Any<CancellationToken>());
        Assert.Null(panel.ErrorMessage);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("2000")]
    public async Task SaveSettings_InvalidPpm_ShowsErrorAndSavesNothing(string ppm)
    {
        (FpgaConnectionViewModel panel, _, IFpgaCounterSettingsStore store, _) = CreatePanel();
        await panel.LoadCommand.ExecuteAsync(null);
        panel.CorrectionPpmText = ppm;

        await panel.SaveSettingsCommand.ExecuteAsync(null);

        Assert.NotNull(panel.ErrorMessage);
        await store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Fact]
    public void DescribeAlarms_ListsEveryActiveAlarm()
    {
        Assert.Equal("Sin alarmas", FpgaConnectionViewModel.DescribeAlarms(FpgaAlarms.None));
        string text = FpgaConnectionViewModel.DescribeAlarms(FpgaAlarms.PllUnlocked | FpgaAlarms.SignalLoss);
        Assert.Contains("PLL", text, StringComparison.Ordinal);
        Assert.Contains("pérdida de señal", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ManualMode_IsShownToTheUser()
    {
        (FpgaConnectionViewModel panel, _, _, _) = CreatePanel(connected: true, mode: FpgaMode.Manual);

        Assert.Contains("MANUAL", panel.ModeText, StringComparison.Ordinal);
    }

    private static (FpgaConnectionViewModel Panel, IFpgaCounterClient Client, IFpgaCounterSettingsStore Store, IInstrumentSettingsAudit Audit) CreatePanel(bool connected = false, FpgaMode mode = FpgaMode.Auto)
    {
        IFpgaCounterClient client = Substitute.For<IFpgaCounterClient>();
        client.State.Returns(connected ? InstrumentConnectionState.Connected : InstrumentConnectionState.Disconnected);
        client.Mode.Returns(mode);
        client.IsSimulated.Returns(true);
        client.AppliedSettings.Returns(connected ? FpgaCounterSettings.Default : null);
        IFpgaCounterSettingsStore store = Substitute.For<IFpgaCounterSettingsStore>();
        store.LoadAsync(default).ReturnsForAnyArgs(FpgaCounterSettings.Default);
        IInstrumentSettingsAudit audit = Substitute.For<IInstrumentSettingsAudit>();
        IUiDispatcher dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        var panel = new FpgaConnectionViewModel(client, store, audit, dispatcher, NullLogger<FpgaConnectionViewModel>.Instance);
        return (panel, client, store, audit);
    }
}
