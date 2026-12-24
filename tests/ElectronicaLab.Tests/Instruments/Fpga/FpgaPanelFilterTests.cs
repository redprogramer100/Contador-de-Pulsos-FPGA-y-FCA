using System.Globalization;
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
/// Filtro de ruido en el panel «Conexión contador FPGA» (ns, lista, frecuencia máxima), estado de la placa, aviso de límite y
/// «Probar filtro», con el cliente real sobre el simulador v1.3 (no se abre ningún puerto).
/// </summary>
public sealed class FpgaPanelFilterTests : IDisposable
{
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private readonly FpgaTestRig _rig = new();
    private readonly IFpgaCounterSettingsStore _store = Substitute.For<IFpgaCounterSettingsStore>();
    private readonly IInstrumentSettingsAudit _audit = Substitute.For<IInstrumentSettingsAudit>();
    private readonly FpgaFilterLimitMonitor _monitor = new();
    private readonly FpgaConnectionViewModel _panel;

    public FpgaPanelFilterTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("es-ES");
        _store.LoadAsync(default).ReturnsForAnyArgs(FpgaCounterSettings.Default);
        IUiDispatcher dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        _panel = new FpgaConnectionViewModel(_rig.Client, _store, _audit, dispatcher, NullLogger<FpgaConnectionViewModel>.Instance, _monitor);
    }

    public void Dispose()
    {
        _panel.Dispose();
        _rig.Dispose();
        CultureInfo.CurrentCulture = _previousCulture;
    }

    // ---------- Filtro en ns ----------

    [Fact]
    public async Task Load_DefaultFilter_IsShownAs200nsRecommended()
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        Assert.Equal("200", _panel.ReferenceFilterNs);
        Assert.Equal("200", _panel.UnderTestFilterNs);
        Assert.Equal("20", _panel.ReferenceFilterText);
        Assert.Equal(FpgaNoiseFilter.Presets[2], _panel.SelectedReferenceFilterPreset);
        Assert.Equal("máx. ≈ 2,5 MHz", _panel.ReferenceMaxFrequencyText);
        Assert.Equal("máx. ≈ 2,5 MHz", _panel.UnderTestMaxFrequencyText);
        Assert.Same(FpgaNoiseFilter.Presets, _panel.FilterPresets);
    }

    [Fact]
    public async Task Load_SavedFilterIsRespected_NotMigrated()
    {
        FpgaCounterSettings saved = FpgaCounterSettings.Default with
        {
            Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 0 },
            UnderTest = FpgaCounterSettings.Default.UnderTest with { FilterCycles = 0 },
        };
        _store.LoadAsync(default).ReturnsForAnyArgs(saved);

        await _panel.LoadCommand.ExecuteAsync(null);

        Assert.Equal("0", _panel.ReferenceFilterNs);
        Assert.Equal("Apagado", _panel.SelectedReferenceFilterPreset?.Label);
        Assert.Equal("máx. ≈ 50 MHz", _panel.ReferenceMaxFrequencyText);
        Assert.Equal(0, _panel.BuildSettings()!.Reference.FilterCycles);
    }

    [Fact]
    public async Task SelectingAPreset_WritesItsNanoseconds()
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        _panel.SelectedUnderTestFilterPreset = FpgaNoiseFilter.Presets[3];

        Assert.Equal("1000", _panel.UnderTestFilterNs);
        Assert.Equal("100", _panel.UnderTestFilterText);
        Assert.Equal("máx. ≈ 500 kHz", _panel.UnderTestMaxFrequencyText);
        Assert.Equal(100, _panel.BuildSettings()!.UnderTest.FilterCycles);
    }

    [Fact]
    public async Task CustomPreset_KeepsTheTypedValue()
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        _panel.SelectedReferenceFilterPreset = FpgaNoiseFilter.Presets[^1];

        Assert.Equal("200", _panel.ReferenceFilterNs);
    }

    [Fact]
    public async Task TypingANonMultipleOfTen_RoundsAndSaysWhatWillBeUsed()
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        _panel.ReferenceFilterNs = "205";

        Assert.True(_panel.SelectedReferenceFilterPreset!.IsCustom);
        Assert.Contains("se usará 210 ns", _panel.ReferenceMaxFrequencyText, StringComparison.Ordinal);
        Assert.Null(_panel.ReferenceFilterError);
        Assert.Equal(21, _panel.BuildSettings()!.Reference.FilterCycles);
        Assert.Equal("205", _panel.ReferenceFilterNs);
    }

    [Theory]
    [InlineData("3000")]
    [InlineData("-10")]
    [InlineData("abc")]
    public async Task InvalidNanoseconds_ShowsErrorAndRefusesToSave(string text)
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        _panel.ReferenceFilterNs = text;
        await _panel.SaveSettingsCommand.ExecuteAsync(null);

        Assert.NotNull(_panel.ReferenceFilterError);
        Assert.Equal(string.Empty, _panel.ReferenceMaxFrequencyText);
        Assert.Null(_panel.BuildSettings());
        Assert.Contains("nanosegundos", _panel.ErrorMessage, StringComparison.Ordinal);
        await _store.DidNotReceiveWithAnyArgs().SaveAsync(default!, default);
    }

    [Fact]
    public async Task LegacyCyclesText_StillWorks()
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        _panel.ReferenceFilterText = "50";

        Assert.Equal("500", _panel.ReferenceFilterNs);
        Assert.Equal(50, _panel.BuildSettings()!.Reference.FilterCycles);
    }

    [Fact]
    public async Task SaveSettings_FilterChange_IsAppliedAndAuditedWithBeforeAndAfter()
    {
        await ConnectAsync();
        _panel.ReferenceFilterNs = "1000";

        await _panel.SaveSettingsCommand.ExecuteAsync(null);

        Assert.Null(_panel.ErrorMessage);
        Assert.Equal(100, _rig.Transport.FilterOf(1));
        await _audit.Received().FpgaSettingsChangedAsync(
            Arg.Is<FpgaCounterSettings?>(previous => previous != null && previous.Reference.FilterCycles == 20),
            Arg.Is<FpgaCounterSettings>(current => current.Reference.FilterCycles == 100),
            Arg.Any<CancellationToken>());
        Assert.Contains("filtro 1 µs", _panel.BoardSummaryText, StringComparison.Ordinal);
    }

    // ---------- Estado de la placa y aviso de límite ----------

    [Fact]
    public async Task Connect_ReadsTheBoardAndShowsItsSummary()
    {
        await ConnectAsync();

        Assert.Equal(
            "Firmware 1.0 · CH1 BNC1 5 V · flanco subida · filtro 200 ns | CH2 BNC2 5 V · flanco subida · filtro 200 ns",
            _panel.BoardSummaryText);
        Assert.Contains("CH? 1", _rig.Transport.Received);
        Assert.Contains("CH? 2", _rig.Transport.Received);
    }

    [Fact]
    public async Task Connect_CleanLowFrequencySignal_NoFilterWarning()
    {
        await ConnectAsync();

        Assert.Null(_panel.FilterLimitWarningText);
        Assert.False(_panel.HasFilterLimitWarning);
    }

    [Fact]
    public async Task Connect_SignalAboveHalfTheFilterLimit_WarnsHereAndInTheMonitor_ThenDisconnectClears()
    {
        _rig.Signal.UnderTestHz = 2_000_000;

        await ConnectAsync();

        Assert.True(_panel.HasFilterLimitWarning);
        Assert.Contains("IBP (C2)", _panel.FilterLimitWarningText, StringComparison.Ordinal);
        Assert.Equal(_panel.FilterLimitWarningText, _monitor.WarningText);
        Assert.True(_panel.IsConnected);

        await _panel.DisconnectCommand.ExecuteAsync(null);

        Assert.Null(_panel.FilterLimitWarningText);
        Assert.Null(_monitor.WarningText);
        Assert.Null(_panel.BoardSummaryText);
    }

    [Fact]
    public async Task MonitorWarningFromAcquisition_ReachesThePanel()
    {
        await _panel.LoadCommand.ExecuteAsync(null);

        _monitor.Report(FpgaCounterSettings.Default, 2e6, null);

        Assert.Contains("Patrón (C1)", _panel.FilterLimitWarningText, StringComparison.Ordinal);
    }

    // ---------- Probar filtro ----------

    [Fact]
    public async Task RunFilterTest_EnabledOnlyConnectedInAutoAndNotMeasuring()
    {
        await _panel.LoadCommand.ExecuteAsync(null);
        Assert.False(_panel.RunFilterTestCommand.CanExecute(null));

        await ConnectAsync();
        Assert.True(_panel.RunFilterTestCommand.CanExecute(null));

        _panel.IsMeasurementInProgress = true;
        Assert.False(_panel.RunFilterTestCommand.CanExecute(null));
        _panel.IsMeasurementInProgress = false;

        _rig.Transport.SetMode(FpgaMode.Manual);
        await FpgaTestRig.WaitUntilAsync(() => !_panel.RunFilterTestCommand.CanExecute(null), "el modo MANUAL deshabilita la prueba");
    }

    [Fact]
    public async Task RunFilterTest_Passes_ShowsVerdictRestoresAndAudits()
    {
        await ConnectAsync();

        Task run = _panel.RunFilterTestCommand.ExecuteAsync(null);
        await WaitForGateAsync();
        Assert.True(_panel.IsFilterTestRunning);
        _rig.Clock.Advance(TimeSpan.FromSeconds(FpgaConnectionViewModel.DefaultFilterTestSeconds));
        await run;

        Assert.False(_panel.IsFilterTestRunning);
        Assert.True(_panel.FilterTestPasses);
        Assert.True(_panel.HasFilterTestResult);
        Assert.StartsWith("El filtro no pierde pulsos", _panel.FilterTestResultText, StringComparison.Ordinal);
        Assert.Contains("GATE 10000 1,2", _rig.Transport.Received);
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Contains("CH2 BNC2 5 V", _panel.BoardSummaryText, StringComparison.Ordinal);
        await _audit.Received(1).FpgaFilterTestedAsync(Arg.Is<FpgaFilterTestResult>(result => result.Passes), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RunFilterTest_Cancelled_RestoresAndSaysSo()
    {
        await ConnectAsync();
        _panel.FilterTestDurationText = "5";

        Task run = _panel.RunFilterTestCommand.ExecuteAsync(null);
        await WaitForGateAsync();
        _panel.CancelCommand.Execute(null);
        await run;

        Assert.False(_panel.FilterTestPasses);
        Assert.Contains("cancelada", _panel.FilterTestResultText, StringComparison.Ordinal);
        Assert.Contains("GATE 5000 1,2", _rig.Transport.Received);
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(20, _rig.Transport.FilterOf(1));
        await _audit.Received(1).FpgaFilterTestedAsync(Arg.Is<FpgaFilterTestResult>(result => result.Status == FpgaFilterTestStatus.Cancelled), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("601")]
    [InlineData("diez")]
    public async Task RunFilterTest_InvalidDuration_ShowsErrorWithoutSending(string text)
    {
        await ConnectAsync();
        int before = _rig.Transport.Received.Count;
        _panel.FilterTestDurationText = text;

        await _panel.RunFilterTestCommand.ExecuteAsync(null);

        Assert.Contains("entre 1 y 600", _panel.ErrorMessage, StringComparison.Ordinal);
        Assert.Equal(before, _rig.Transport.Received.Count);
    }

    [Fact]
    public async Task FilterTestAudit_WritesTheResult()
    {
        ISessionService session = Substitute.For<ISessionService>();
        session.Current.Returns(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch));
        IAuditLog log = Substitute.For<IAuditLog>();
        var audit = new InstrumentSettingsAudit(session, log);
        var result = new FpgaFilterTestResult(FpgaFilterTestStatus.Completed, 1, 20, 10_000, 2500, 2500, true, "ok", new FpgaRestoreOutcome(true, [], null));

        await audit.FpgaFilterTestedAsync(result);

        await log.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.EventType == AuditEventType.InstrumentSettingsChanged
                && entry.Detail == "contador=FPGA; prueba-filtro=pasa; fuente=1; filtro-ns=200; compuerta-ms=10000; sin-filtro=2500; con-filtro=2500; restaurado=si"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SettingsAudit_FilterAndSourceChanges_AreWrittenInNanoseconds()
    {
        ISessionService session = Substitute.For<ISessionService>();
        IAuditLog log = Substitute.For<IAuditLog>();
        var audit = new InstrumentSettingsAudit(session, log);
        FpgaCounterSettings before = FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 0 } };
        FpgaCounterSettings after = FpgaCounterSettings.Default with { UnderTest = FpgaCounterSettings.Default.UnderTest with { Source = 2 } };

        await audit.FpgaSettingsChangedAsync(before, after);

        await log.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.Detail == "contador=FPGA; filtro-patron-ns=0->200; fuente-ibp=3->2"),
            Arg.Any<CancellationToken>());
    }

    private async Task ConnectAsync()
    {
        await _panel.LoadCommand.ExecuteAsync(null);
        await _panel.RefreshPortsCommand.ExecuteAsync(null);
        await _panel.ConnectCommand.ExecuteAsync(null);
        Assert.True(_panel.IsConnected, _panel.ErrorMessage);
    }

    private Task WaitForGateAsync() =>
        FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Any(command => command.StartsWith("GATE ", StringComparison.Ordinal)), "se abre la compuerta");
}
