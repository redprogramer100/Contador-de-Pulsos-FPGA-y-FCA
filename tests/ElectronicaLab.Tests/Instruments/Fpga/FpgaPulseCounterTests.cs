using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>Adaptador <see cref="FpgaPulseCounter"/> sobre el cliente real y el simulador (plan §6.2 y §6.4).</summary>
public sealed class FpgaPulseCounterTests : IDisposable
{
    private readonly FpgaTestRig _rig = new(frequencyErrorPpm: -16);
    private readonly FpgaPulseCounter _counter;

    public FpgaPulseCounterTests()
    {
        _counter = new FpgaPulseCounter(_rig.Client, _rig.Clock, TimeSpan.FromSeconds(3));
    }

    public void Dispose() => _rig.Dispose();

    private static FpgaCounterSettings WithPpm(double ppm) => FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = ppm };

    private async Task<CounterGateResult> RunGateAsync(TimeSpan gate, Action? duringGate = null)
    {
        await _counter.PrepareGateAsync(gate, CancellationToken.None);
        CounterGateStart start = await _counter.StartGateAsync(CancellationToken.None);
        Task<CounterGateResult> complete = _counter.CompleteGateAsync(start, gate, CancellationToken.None);
        duringGate?.Invoke();
        _rig.Clock.Advance(gate);
        return await complete;
    }

    [Fact]
    public async Task Readiness_FollowsConnectionAndMode()
    {
        Assert.False(_counter.IsReady);
        Assert.Contains("no está conectado", _counter.NotReadyReason, StringComparison.Ordinal);

        await _rig.ConnectAsync();
        Assert.True(_counter.IsReady);
        Assert.Null(_counter.NotReadyReason);
        Assert.Equal(CounterKind.Fpga, _counter.Kind);
        Assert.Equal("Contador FPGA", _counter.DisplayName);
        Assert.True(_counter.IsSimulated);

        _rig.Transport.SetMode(FpgaMode.Manual);
        await FpgaTestRig.WaitUntilAsync(() => !_counter.IsReady, "llega el !MODO MAN");
        Assert.Contains("MANUAL", _counter.NotReadyReason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_ChecksModeAndConfig_ThenClears()
    {
        await _rig.ConnectAsync();
        int before = _rig.Transport.Received.Count;

        await _counter.PrepareGateAsync(TimeSpan.FromSeconds(60), CancellationToken.None);

        Assert.Equal(["STAT?", "CH? 1", "CH? 2", "CLR", "ALM:CLR"], _rig.Transport.Received.Skip(before));
    }

    [Fact]
    public async Task Prepare_InManualMode_Refused()
    {
        await _rig.ConnectAsync();
        _rig.Transport.SetMode(FpgaMode.Manual);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Contains("AUTO", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Prepare_AfterBoardPowerCycle_ReappliesTheNoiseFilter()
    {
        // Firmware v1.3: tras apagar la placa las fuentes ya son las de los BNC a 5 V, pero el filtro vuelve a 0.
        await _rig.ConnectAsync();
        _rig.Transport.PowerCycle();
        Assert.Equal(1, _rig.Transport.SourceOf(1));
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(0, _rig.Transport.FilterOf(1));

        await _counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Equal(FpgaNoiseFilter.RecommendedCycles, _rig.Transport.FilterOf(1));
        Assert.Equal(FpgaNoiseFilter.RecommendedCycles, _rig.Transport.FilterOf(2));
        Assert.Equal(2, _rig.Transport.Received.Count(command => command == "CH:FILT 1 20"));
    }

    [Fact]
    public async Task Prepare_AfterBoardPowerCycle_WithOtherSource_ReappliesTheSource()
    {
        FpgaCounterSettings settings = FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { Source = 5 } };
        await _rig.ConnectAsync(settings);
        _rig.Transport.PowerCycle();

        await _counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Equal(5, _rig.Transport.SourceOf(1));
        Assert.Equal(2, _rig.Transport.Received.Count(command => command == "CH:SRC 1 5"));
    }

    [Fact]
    public async Task MeasureFrequencies_NearTheFilterLimit_ReportsWarningWithoutFailing()
    {
        var monitor = new FpgaFilterLimitMonitor();
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock, TimeSpan.FromSeconds(3), monitor);

        // Filtro de 1 µs: deja pasar hasta 500 kHz; una señal de 300 kHz supera el 50 % y se avisa.
        FpgaCounterSettings settings = FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 100 } };
        _rig.Signal.ReferenceHz = 300_000;
        await _rig.ConnectAsync(settings);

        CounterFrequencies frequencies = await counter.MeasureFrequenciesAsync(CancellationToken.None);

        Assert.NotNull(frequencies.ReferenceHz);
        Assert.NotNull(monitor.WarningText);
        Assert.Contains("Patrón (C1)", monitor.WarningText, StringComparison.Ordinal);
        Assert.DoesNotContain("IBP", monitor.WarningText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gate_SingleCommand_RawTimeExact_CorrectedWithPpm_PulsesNotCorrected()
    {
        await _rig.ConnectAsync(WithPpm(-16));

        CounterGateResult result = await RunGateAsync(TimeSpan.FromSeconds(60));

        Assert.Single(_rig.Transport.Received, command => command.StartsWith("GATE ", StringComparison.Ordinal));
        Assert.Contains("GATE 60000 1,2", _rig.Transport.Received);
        Assert.Equal(TimeSpan.FromSeconds(60), result.RawDuration);
        Assert.Equal(60 * (1 - 16e-6), result.Duration.TotalSeconds, 9);
        Assert.Equal(-16, result.TimeBaseCorrectionPpm);
        Assert.Equal((long)Math.Floor(250 * (1 - 16e-6) * 60), result.ReferencePulses); // 14999
        Assert.Equal((long)Math.Floor(252 * (1 - 16e-6) * 60), result.UnderTestPulses);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task Frequencies_CorrectedWithTheSamePpm()
    {
        // El simulador mide con −16 ppm; con la corrección −16 ppm la frecuencia vuelve a la de la señal.
        await _rig.ConnectAsync(WithPpm(-16));
        await RunGateAsync(TimeSpan.FromSeconds(1));

        CounterFrequencies frequencies = await _counter.MeasureFrequenciesAsync(CancellationToken.None);

        Assert.Equal(250, frequencies.ReferenceHz!.Value, 4);
        Assert.Equal(252, frequencies.UnderTestHz!.Value, 4);
    }

    [Fact]
    public async Task Frequencies_NoSignal_AreNull()
    {
        _rig.Signal.UnderTestHz = 0;
        await _rig.ConnectAsync();

        CounterFrequencies frequencies = await _counter.MeasureFrequenciesAsync(CancellationToken.None);

        Assert.NotNull(frequencies.ReferenceHz);
        Assert.Null(frequencies.UnderTestHz);
    }

    [Theory]
    [InlineData(FpgaAlarms.PllUnlocked)]
    [InlineData(FpgaAlarms.CounterOverflow)]
    public async Task Gate_InvalidatingAlarm_FailsTheReading(FpgaAlarms alarm)
    {
        await _rig.ConnectAsync();

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => RunGateAsync(TimeSpan.FromSeconds(1), () => _rig.Transport.RaiseAlarm(alarm)));

        Assert.Equal(InstrumentErrorKind.InstrumentRejected, ex.Kind);
        Assert.Contains("no vale", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Gate_SignalLoss_IsOnlyAWarning()
    {
        await _rig.ConnectAsync();

        CounterGateResult result = await RunGateAsync(TimeSpan.FromSeconds(1), () => _rig.Transport.RaiseAlarm(FpgaAlarms.SignalLoss));

        Assert.Single(result.Warnings);
        Assert.Contains("pérdida de señal", result.Warnings[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiveCounts_UseTheConfiguredChannels()
    {
        await _rig.ConnectAsync();
        await _counter.PrepareGateAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
        await _counter.StartGateAsync(CancellationToken.None);
        _rig.Clock.Advance(TimeSpan.FromSeconds(2));

        CounterLiveCounts live = await _counter.ReadLiveCountsAsync(CancellationToken.None);

        Assert.Equal((long)Math.Floor(250 * (1 - 16e-6) * 2), live.ReferencePulses);
        Assert.Equal((long)Math.Floor(252 * (1 - 16e-6) * 2), live.UnderTestPulses);
        Assert.Equal(TimeSpan.FromSeconds(2), live.Elapsed);
        await _counter.AbortGateAsync();
        Assert.Equal("ALM:CLR", _rig.Transport.Received[^1]);
    }

    [Fact]
    public async Task Abort_NeverThrows_EvenDisconnectedOrInManual()
    {
        await _counter.AbortGateAsync();
        await _rig.ConnectAsync();
        _rig.Transport.SetMode(FpgaMode.Manual);
        await _counter.AbortGateAsync();
    }

    [Fact]
    public async Task Start_WithoutPrepare_InvalidState()
    {
        await _rig.ConnectAsync();

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _counter.StartGateAsync(CancellationToken.None));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
    }
}
