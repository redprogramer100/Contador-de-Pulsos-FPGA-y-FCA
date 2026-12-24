using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>«Probar filtro» (análisis de la señal §4) sobre el cliente real y el simulador v1.3.</summary>
public sealed class FpgaFilterTestRunnerTests : IDisposable
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    private readonly FpgaTestRig _rig = new();
    private readonly FpgaFilterTestRunner _runner;

    public FpgaFilterTestRunnerTests()
    {
        _runner = new FpgaFilterTestRunner(_rig.Client);
    }

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task Run_CleanSignal_SameCounts_PassesAndRestores()
    {
        await _rig.ConnectAsync();
        int before = _rig.Transport.Received.Count;

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.Equal(FpgaFilterTestStatus.Completed, result.Status);
        Assert.True(result.Passes);
        Assert.Equal(2500, result.UnfilteredCount);
        Assert.Equal(result.UnfilteredCount, result.FilteredCount);
        Assert.Equal(20, result.FilterCycles);
        Assert.StartsWith("El filtro no pierde pulsos", result.Verdict, StringComparison.Ordinal);
        IReadOnlyList<string> sent = _rig.Transport.Received.Skip(before).ToList();
        Assert.Contains("CH:FILT 1 0", sent);
        Assert.Contains("CH:SRC 2 1", sent);
        Assert.Contains("CH:FILT 2 20", sent);
        Assert.Contains("GATE 10000 1,2", sent);
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_NoisySignal_UnfilteredCountsMore_FailsWithExplanationAndRestores()
    {
        await _rig.ConnectAsync();
        _rig.Transport.NoiseGlitchesPerSecond = 5;

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.False(result.Passes);
        Assert.Equal(50, result.Difference);
        Assert.Equal(50e6 / 2550, result.RelativeDifferencePpm!.Value, 6); // 2550 sin filtro (2500 + 50 picos)
        Assert.Contains("más cortos que 200 ns", result.Verdict, StringComparison.Ordinal);
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_UsesTheConfiguredFilter()
    {
        await _rig.ConnectAsync(FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 50 } });

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.Equal(50, result.FilterCycles);
        Assert.Contains("CH:FILT 2 50", _rig.Transport.Received);
        Assert.Equal(50, _rig.Transport.FilterOf(1));
        Assert.Equal(20, _rig.Transport.FilterOf(2));
    }

    [Fact]
    public async Task Run_Cancelled_CancelsTheGateAndRestores()
    {
        await _rig.ConnectAsync();
        using var cancellation = new CancellationTokenSource();
        Task<FpgaFilterTestResult> run = _runner.RunAsync(Duration, null, cancellation.Token);
        await WaitForGateAsync();

        await cancellation.CancelAsync();
        FpgaFilterTestResult result = await run;

        Assert.Equal(FpgaFilterTestStatus.Cancelled, result.Status);
        Assert.False(result.Passes);
        Assert.Null(result.UnfilteredCount);
        Assert.Contains("CLR", _rig.Transport.Received.SkipWhile(command => !command.StartsWith("GATE ", StringComparison.Ordinal)));
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_PortLostDuringGate_FailsAndWarnsThatTheBoardWasNotRestored()
    {
        await _rig.ConnectAsync();
        Task<FpgaFilterTestResult> run = _runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();

        _rig.Transport.IsPortLost = true;
        _rig.Clock.Advance(Duration + FpgaFilterTestRunner.GateEndMargin + TimeSpan.FromSeconds(1));
        FpgaFilterTestResult result = await run;

        Assert.Equal(FpgaFilterTestStatus.Failed, result.Status);
        Assert.False(result.Restore.Verified);
        Assert.Contains("ATENCIÓN", result.Describe(), StringComparison.Ordinal);
        Assert.Contains("prueba-filtro=fallo", result.AuditDetail(), StringComparison.Ordinal);
        Assert.Contains("restaurado=no", result.AuditDetail(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_InManualMode_IsRefusedWithoutTouchingTheChannels()
    {
        await _rig.ConnectAsync();
        _rig.Transport.SetMode(FpgaMode.Manual);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Client.Mode == FpgaMode.Manual, "llega el !MODO MAN");
        int before = _rig.Transport.Received.Count;

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _runner.RunAsync(Duration, null, CancellationToken.None));

        Assert.Contains("AUTO", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_rig.Transport.Received.Skip(before), command => command.StartsWith("CH:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_NotConnected_IsRefused()
    {
        await Assert.ThrowsAsync<InstrumentException>(() => _runner.RunAsync(Duration, null, CancellationToken.None));
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(601)]
    public async Task Run_DurationOutOfRange_Throws(double seconds)
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _runner.RunAsync(TimeSpan.FromSeconds(seconds), null, CancellationToken.None));
    }

    [Fact]
    public void DefaultFilterCycles_PrefersTheConfiguredFilter_ThenTheRecommended()
    {
        FpgaCounterSettings none = FpgaCounterSettings.Default with
        {
            Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 0 },
            UnderTest = FpgaCounterSettings.Default.UnderTest with { FilterCycles = 0 },
        };

        Assert.Equal(20, FpgaFilterTestRunner.DefaultFilterCycles(none));
        Assert.Equal(30, FpgaFilterTestRunner.DefaultFilterCycles(none with { UnderTest = none.UnderTest with { FilterCycles = 30 } }));
    }

    private static void AssertRestoredChannels(FpgaFilterTestResult result)
    {
        Assert.True(result.Restore.Verified);
        Assert.Equal(2, result.Restore.Channels.Count);
    }

    private void AssertRestored(FpgaFilterTestResult result)
    {
        AssertRestoredChannels(result);
        Assert.Equal(1, _rig.Transport.SourceOf(1));
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(_rig.Client.AppliedSettings!.Reference.FilterCycles, _rig.Transport.FilterOf(1));
        Assert.Equal(_rig.Client.AppliedSettings.UnderTest.FilterCycles, _rig.Transport.FilterOf(2));
        Assert.Contains("CH? 2", _rig.Transport.Received.TakeLast(2));
        Assert.Contains("comprobada con CH?", result.Describe(), StringComparison.Ordinal);
    }

    private async Task<FpgaFilterTestResult> RunToEndAsync()
    {
        Task<FpgaFilterTestResult> run = _runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();
        _rig.Clock.Advance(Duration);
        return await run;
    }

    private Task WaitForGateAsync() =>
        FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Any(command => command.StartsWith("GATE ", StringComparison.Ordinal)), "se abre la compuerta");
}
