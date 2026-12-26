using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>«Probar filtro» (análisis de la señal §4, dos pasadas: patrón e IBP) sobre el cliente real y el simulador v1.3.</summary>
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
        FpgaFilterInputResult reference = result.For(FpgaFilterTestInput.Reference)!;
        Assert.Equal(2500, reference.UnfilteredCount);
        Assert.Equal(reference.UnfilteredCount, reference.FilteredCount);
        Assert.Equal(20, reference.FilterCycles);
        Assert.Equal(1, reference.Source);
        FpgaFilterInputResult underTest = result.For(FpgaFilterTestInput.UnderTest)!;
        Assert.Equal(2520, underTest.UnfilteredCount);
        Assert.Equal(underTest.UnfilteredCount, underTest.FilteredCount);
        Assert.Equal(3, underTest.Source);
        Assert.StartsWith("El filtro no pierde pulsos en las dos entradas", result.Verdict, StringComparison.Ordinal);
        IReadOnlyList<string> sent = _rig.Transport.Received.Skip(before).ToList();
        Assert.Contains("CH:FILT 1 0", sent);
        Assert.Contains("CH:SRC 2 1", sent);
        Assert.Contains("CH:FILT 2 20", sent);
        Assert.Contains("CH:SRC 1 3", sent);
        Assert.Equal(2, sent.Count(command => command == "GATE 10000 1,2"));
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_NoisySignal_UnfilteredCountsMore_FailsWithExplanationAndRestores()
    {
        await _rig.ConnectAsync();
        _rig.Transport.NoiseGlitchesPerSecond = 5;

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.False(result.Passes);
        FpgaFilterInputResult reference = result.For(FpgaFilterTestInput.Reference)!;
        Assert.Equal(50, reference.Difference);
        Assert.Equal(50e6 / 2550, reference.RelativeDifferencePpm!.Value, 6); // 2550 sin filtro (2500 + 50 picos)
        Assert.Equal(FpgaFilterInputOutcome.Fails, result.For(FpgaFilterTestInput.UnderTest)!.Outcome);
        Assert.Contains("más cortos que 200 ns", result.Verdict, StringComparison.Ordinal);
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_UsesTheConfiguredFilter()
    {
        await _rig.ConnectAsync(FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 50 } });

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.Equal(50, result.For(FpgaFilterTestInput.Reference)!.FilterCycles);
        Assert.Equal(20, result.For(FpgaFilterTestInput.UnderTest)!.FilterCycles);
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
        Assert.Single(result.Inputs);
        Assert.Null(result.Inputs[0].UnfilteredCount);
        Assert.Equal(1, _rig.Transport.Received.Count(command => command.StartsWith("GATE ", StringComparison.Ordinal)));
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

    [Fact]
    public async Task Run_NoSignalOnTheUnderTestInput_SaysSoWithoutFailingTheFilter()
    {
        _rig.Signal.UnderTestHz = 0;
        await _rig.ConnectAsync();

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.Equal(FpgaFilterTestStatus.Completed, result.Status);
        Assert.True(result.Passes);
        Assert.Equal(FpgaFilterInputOutcome.Passes, result.For(FpgaFilterTestInput.Reference)!.Outcome);
        Assert.Equal(FpgaFilterInputOutcome.NoSignal, result.For(FpgaFilterTestInput.UnderTest)!.Outcome);
        Assert.Contains("Sin señal en BNC2 5 V: no se pudo probar", result.Verdict, StringComparison.Ordinal);
        Assert.Contains("ibp=sin-senal", result.AuditDetail(), StringComparison.Ordinal);
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_NoSignalOnAnyInput_DoesNotPass()
    {
        _rig.Signal.ReferenceHz = 0;
        _rig.Signal.UnderTestHz = 0;
        await _rig.ConnectAsync();

        FpgaFilterTestResult result = await RunToEndAsync();

        Assert.False(result.Passes);
        Assert.All(result.Inputs, input => Assert.Equal(FpgaFilterInputOutcome.NoSignal, input.Outcome));
        Assert.StartsWith("No llegó señal a ninguna", result.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_SecondPassUsesTheUnderTestInputAndItsOwnFilter()
    {
        FpgaCounterSettings settings = FpgaCounterSettings.Default with { UnderTest = FpgaCounterSettings.Default.UnderTest with { FilterCycles = 100 } };
        await _rig.ConnectAsync(settings);
        int before = _rig.Transport.Received.Count;

        FpgaFilterTestResult result = await RunToEndAsync();

        List<string> secondPass = _rig.Transport.Received.Skip(before)
            .SkipWhile(command => !command.StartsWith("GATE ", StringComparison.Ordinal)).Skip(1)
            .TakeWhile(command => !command.StartsWith("GATE ", StringComparison.Ordinal)).ToList();
        Assert.Contains("CH:SRC 1 3", secondPass);
        Assert.Contains("CH:FILT 1 0", secondPass);
        Assert.Contains("CH:SRC 2 3", secondPass);
        Assert.Contains("CH:FILT 2 100", secondPass);
        Assert.Equal(100, result.For(FpgaFilterTestInput.UnderTest)!.FilterCycles);
        AssertRestored(result);
    }

    [Fact]
    public async Task Run_FailureInTheFirstPass_SkipsTheSecondAndRestores()
    {
        await _rig.ConnectAsync();
        Task<FpgaFilterTestResult> run = _runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();

        _rig.Transport.SetMode(FpgaMode.Manual);
        FpgaFilterTestResult result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(FpgaFilterTestStatus.Failed, result.Status);
        Assert.Single(result.Inputs);
        Assert.Equal(FpgaFilterInputOutcome.NotMeasured, result.Inputs[0].Outcome);
        Assert.Contains("MANUAL", result.Verdict, StringComparison.Ordinal);
        Assert.True(result.Restore.Verified, result.Describe());
        Assert.Equal(1, _rig.Transport.Received.Count(command => command.StartsWith("GATE ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Run_WhileAnotherGateIsOpen_SaysItDidNotRun_NotThatItCouldNotRestore()
    {
        await _rig.ConnectAsync();
        await _rig.Client.ClearAsync();
        await _rig.Client.StartGateAsync(10_000);

        FpgaFilterTestResult result = await _runner.RunAsync(Duration, null, CancellationToken.None);

        Assert.StartsWith("No se ejecutó: hay una medición o compuerta en curso", result.Describe(), StringComparison.Ordinal);
        Assert.Contains("No se cambió nada en la placa", result.Describe(), StringComparison.Ordinal);
        Assert.DoesNotContain("restaurar", result.Describe(), StringComparison.OrdinalIgnoreCase);
        Assert.False(result.Restore.Attempted);
        Assert.Contains("prueba-filtro=no-ejecutada; restaurado=no-hacia-falta", result.AuditDetail(), StringComparison.Ordinal);
    }

    [Fact]
    public void DefaultFilterCycles_ForTheUnderTestInput_PrefersItsOwnFilter()
    {
        FpgaCounterSettings settings = FpgaCounterSettings.Default with { UnderTest = FpgaCounterSettings.Default.UnderTest with { FilterCycles = 100 } };

        Assert.Equal(20, FpgaFilterTestRunner.DefaultFilterCycles(settings, FpgaFilterTestInput.Reference));
        Assert.Equal(100, FpgaFilterTestRunner.DefaultFilterCycles(settings, FpgaFilterTestInput.UnderTest));
        Assert.Equal(20, FpgaFilterTestRunner.DefaultFilterCycles(settings with { UnderTest = settings.UnderTest with { FilterCycles = 0 } }, FpgaFilterTestInput.UnderTest));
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
        await WaitForGateAsync(1);
        _rig.Clock.Advance(Duration);
        await WaitForGateAsync(2);
        _rig.Clock.Advance(Duration);
        return await run;
    }

    private Task WaitForGateAsync(int count = 1) =>
        FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Count(command => command.StartsWith("GATE ", StringComparison.Ordinal)) >= count, $"se abre la compuerta {count}");
}
