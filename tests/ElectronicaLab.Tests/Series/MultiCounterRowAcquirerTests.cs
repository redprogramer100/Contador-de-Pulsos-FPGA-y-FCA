using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Infrastructure.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Orquestador de una fila con uno o dos contadores (ADR 0012, plan §5 y §11): con un FCA3100 hace la secuencia de
/// siempre; con «Ambos» arranca casi a la vez; un fallo de un equipo no afecta al otro; «Parar» aborta los dos.
/// </summary>
public sealed class MultiCounterRowAcquirerTests
{
    private static readonly TimeSpan Gate = TimeSpan.FromSeconds(2);

    // ---------- Lógica con dobles de prueba ----------

    [Fact]
    public async Task Both_Succeed_OutcomesInRequestedOrder_AndStartSkewFromTimestamps()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var fca = new FakePulseCounter(CounterKind.Fca3100, clock);
        var fpga = new FakePulseCounter(CounterKind.Fpga, clock) { StartOffset = TimeSpan.FromMilliseconds(3.5) };
        var acquirer = new MultiCounterRowAcquirer([fca, fpga], clock);
        var progress = new List<CounterRowProgress>();

        MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], Gate, item => { lock (progress) { progress.Add(item); } }, CancellationToken.None);

        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], row.Outcomes.Select(outcome => outcome.Counter));
        Assert.All(row.Outcomes, outcome => Assert.True(outcome.Succeeded));
        Assert.Equal(3.5, row.StartSkewMilliseconds!.Value, 6);
        Assert.Equal(fpga.Pulses, row.Outcomes[1].Acquisition!.ReferencePulses);
        Assert.Equal(TimeSpan.FromSeconds(2), row.Outcomes[1].Acquisition!.GateDuration);
        Assert.Equal(123.0, row.Outcomes[1].Acquisition!.ReferenceFrequencyHz);
        Assert.NotNull(row.Outcomes[0].Gate);
        Assert.Contains(progress, item => item.Counter == CounterKind.Fca3100);
        Assert.Contains(progress, item => item.Counter == CounterKind.Fpga && item.Progress.Remaining == TimeSpan.Zero);
        Assert.Equal(["Prepare", "Start", "Complete", "Frequencies"], fpga.Calls.Where(call => call != "Live"));
        Assert.Equal(0, fca.AbortCalls);
    }

    [Fact]
    public async Task OneFailsDuringGate_OtherIsComplete_FailedOneIsAborted()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var fca = new FakePulseCounter(CounterKind.Fca3100, clock);
        var fpga = new FakePulseCounter(CounterKind.Fpga, clock) { FailAt = "Complete" };
        var acquirer = new MultiCounterRowAcquirer([fca, fpga], clock);

        MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], Gate, null, CancellationToken.None);

        Assert.True(row.Outcomes[0].Succeeded);
        Assert.False(row.Outcomes[1].Succeeded);
        Assert.Equal("Falla simulada en Complete", row.Outcomes[1].FailureMessage);
        Assert.Equal(InstrumentErrorKind.Communication, row.Outcomes[1].FailureKind);
        Assert.Null(row.Outcomes[1].Acquisition);
        Assert.NotNull(row.Outcomes[1].Start);
        Assert.Equal(1, fpga.AbortCalls);
        Assert.Equal(0, fca.AbortCalls);
    }

    [Fact]
    public async Task OneFailsToPrepare_ItDoesNotOpen_OtherMeasures_NoSkew()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var fca = new FakePulseCounter(CounterKind.Fca3100, clock);
        var fpga = new FakePulseCounter(CounterKind.Fpga, clock) { FailAt = "Prepare" };
        var acquirer = new MultiCounterRowAcquirer([fca, fpga], clock);

        MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], Gate, null, CancellationToken.None);

        Assert.True(row.Outcomes[0].Succeeded);
        Assert.False(row.Outcomes[1].Succeeded);
        Assert.Null(row.Outcomes[1].Start);
        Assert.DoesNotContain("Start", fpga.Calls);
        Assert.Null(row.StartSkewMilliseconds);
    }

    [Fact]
    public async Task AllFailToPrepare_NothingIsOpened()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var fca = new FakePulseCounter(CounterKind.Fca3100, clock) { FailAt = "Prepare" };
        var fpga = new FakePulseCounter(CounterKind.Fpga, clock) { FailAt = "Prepare" };
        var acquirer = new MultiCounterRowAcquirer([fca, fpga], clock);

        MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], Gate, null, CancellationToken.None);

        Assert.All(row.Outcomes, outcome => Assert.False(outcome.Succeeded));
        Assert.DoesNotContain("Start", fca.Calls);
        Assert.DoesNotContain("Start", fpga.Calls);
    }

    [Fact]
    public async Task Stop_AbortsBothGates_AndThrows()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var fca = new FakePulseCounter(CounterKind.Fca3100, clock);
        var fpga = new FakePulseCounter(CounterKind.Fpga, clock);
        var acquirer = new MultiCounterRowAcquirer([fca, fpga], clock);
        using var stop = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], TimeSpan.FromSeconds(60), _ => stop.Cancel(), stop.Token));

        Assert.True(fca.AbortCalls >= 1);
        Assert.True(fpga.AbortCalls >= 1);
    }

    [Fact]
    public async Task ProgrammingError_AbortsAndPropagates()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var fca = new FakePulseCounter(CounterKind.Fca3100, clock) { ThrowUnexpectedAt = "Live" };
        var fpga = new FakePulseCounter(CounterKind.Fpga, clock);
        var acquirer = new MultiCounterRowAcquirer([fca, fpga], clock);

        await Assert.ThrowsAsync<InvalidOperationException>(() => acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], Gate, null, CancellationToken.None));

        Assert.True(fca.AbortCalls >= 1);
        Assert.True(fpga.AbortCalls >= 1);
    }

    [Fact]
    public async Task InvalidRequests_ArgumentException()
    {
        var clock = new ManualTimeProvider();
        var acquirer = new MultiCounterRowAcquirer([new FakePulseCounter(CounterKind.Fca3100, clock)], clock);

        await Assert.ThrowsAsync<ArgumentException>(() => acquirer.AcquireAsync([], Gate, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fca3100], Gate, null, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() => acquirer.AcquireAsync([CounterKind.Fpga], Gate, null, CancellationToken.None));
        Assert.Throws<ArgumentException>(() => new MultiCounterRowAcquirer([new FakePulseCounter(CounterKind.Fpga, clock), new FakePulseCounter(CounterKind.Fpga, clock)], clock));
    }

    [Fact]
    public void StartSkew_IsFpgaMinusFca_InMilliseconds()
    {
        var clock = new ManualTimeProvider();

        Assert.Equal(-2.5, MultiCounterRowAcquirer.StartSkewMilliseconds(clock, TimeSpan.FromMilliseconds(10).Ticks, TimeSpan.FromMilliseconds(7.5).Ticks), 9);
    }

    // ---------- Un solo FCA3100: misma secuencia que hoy ----------

    [Fact]
    public async Task SingleFca3100_SendsExactlyTheSameScpiAsTheCurrentAcquirer_AndSameData()
    {
        (Fca3100Client oldClient, SimulatedFca3100TransportFactory oldFactory, ManualTimeProvider oldClock) = await ArmedFcaAsync();
        (Fca3100Client newClient, SimulatedFca3100TransportFactory newFactory, ManualTimeProvider newClock) = await ArmedFcaAsync();
        using (oldClient)
        using (newClient)
        {
            oldFactory.LastOpened!.Received.Clear();
            newFactory.LastOpened!.Received.Clear();
            var oldProgress = new List<RowProgress>();
            var newProgress = new List<RowProgress>();

            RowAcquisition expected = await new Fca3100RowAcquirer(oldClient, oldClock).AcquireAsync(Gate, oldProgress.Add, CancellationToken.None);
            var acquirer = new MultiCounterRowAcquirer([new Fca3100PulseCounter(newClient, newClient, newClock)], newClock);
            MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100], Gate, item => newProgress.Add(item.Progress), CancellationToken.None);

            Assert.Equal(oldFactory.LastOpened.Received, newFactory.LastOpened.Received);
            Assert.Equal(expected, row.Outcomes.Single().Acquisition);
            Assert.Equal(oldProgress, newProgress);
            Assert.Null(row.StartSkewMilliseconds);
            Assert.Equal(InstrumentConnectionState.Armed, newClient.State);
        }
    }

    [Fact]
    public async Task SingleFca3100_Stop_SameCommandsAsTheCurrentAcquirer()
    {
        (Fca3100Client oldClient, SimulatedFca3100TransportFactory oldFactory, ManualTimeProvider oldClock) = await ArmedFcaAsync();
        (Fca3100Client newClient, SimulatedFca3100TransportFactory newFactory, ManualTimeProvider newClock) = await ArmedFcaAsync();
        using (oldClient)
        using (newClient)
        {
            oldFactory.LastOpened!.Received.Clear();
            newFactory.LastOpened!.Received.Clear();
            using var stopOld = new CancellationTokenSource();
            using var stopNew = new CancellationTokenSource();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new Fca3100RowAcquirer(oldClient, oldClock).AcquireAsync(TimeSpan.FromSeconds(10), _ => stopOld.Cancel(), stopOld.Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                new MultiCounterRowAcquirer([new Fca3100PulseCounter(newClient, newClient, newClock)], newClock)
                    .AcquireAsync([CounterKind.Fca3100], TimeSpan.FromSeconds(10), _ => stopNew.Cancel(), stopNew.Token));

            Assert.Equal(oldFactory.LastOpened.Received, newFactory.LastOpened.Received);
            Assert.False(newFactory.LastOpened.IsGateOpen);
        }
    }

    [Fact]
    public async Task SingleFca3100_CableUnplugged_FailureInOutcome_ClientInError()
    {
        (Fca3100Client client, SimulatedFca3100TransportFactory factory, ManualTimeProvider clock) = await ArmedFcaAsync();
        using (client)
        {
            var acquirer = new MultiCounterRowAcquirer([new Fca3100PulseCounter(client, client, clock)], clock);

            MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100], TimeSpan.FromSeconds(10), _ => factory.LastOpened!.IsUnplugged = true, CancellationToken.None);

            Assert.False(row.Outcomes.Single().Succeeded);
            Assert.Equal(InstrumentErrorKind.Communication, row.Outcomes.Single().FailureKind);
            Assert.Equal(InstrumentConnectionState.Error, client.State);
        }
    }

    [Fact]
    public async Task SingleFca3100_NotArmed_FailureInOutcome()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var factory = new SimulatedFca3100TransportFactory(clock);
        using Fca3100Client client = CreateFcaClient(factory, clock);
        await client.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        var acquirer = new MultiCounterRowAcquirer([new Fca3100PulseCounter(client, client, clock)], clock);

        MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100], Gate, null, CancellationToken.None);

        Assert.Equal(InstrumentErrorKind.InvalidState, row.Outcomes.Single().FailureKind);
        Assert.DoesNotContain("TOT:GATE ON", factory.LastOpened!.Received);
    }

    // ---------- «Ambos» con los dos simuladores y el reloj real ----------

    [Fact]
    public async Task Both_WithSimulators_StartSkewBelow20Ms_AndSimilarCounts()
    {
        TimeProvider clock = TimeProvider.System;
        var signal = new SimulatedFlowSignal();
        var fcaFactory = new SimulatedFca3100TransportFactory(clock, signal);
        var fpgaFactory = new SimulatedFpgaTransportFactory(clock, signal) { FrequencyErrorPpm = 0 };
        using Fca3100Client fcaClient = CreateFcaClient(fcaFactory, clock);
        using var fpgaClient = new FpgaCounterClient(
            fpgaFactory,
            Options.Create(new FpgaOptions { TimeoutMilliseconds = 2000, ConnectAttempts = 1 }),
            clock,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<FpgaCounterClient>.Instance);
        await fcaClient.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        await fcaClient.ArmAsync(Fca3100Settings.Default);
        await fpgaClient.ConnectAsync(SimulatedFpgaTransportFactory.SimulatedPortName, FpgaCounterSettings.Default);
        var acquirer = new MultiCounterRowAcquirer(
            [new Fca3100PulseCounter(fcaClient, fcaClient, clock), new FpgaPulseCounter(fpgaClient, clock, TimeSpan.FromSeconds(2))],
            clock);

        var skews = new List<double>();
        // Reloj real: con la máquina cargada (pruebas en paralelo) una fila puede salir peor; vale la mejor de 5.
        for (int i = 0; i < 5; i++)
        {
            MultiCounterRowAcquisition row = await acquirer.AcquireAsync([CounterKind.Fca3100, CounterKind.Fpga], TimeSpan.FromMilliseconds(400), null, CancellationToken.None);

            Assert.All(row.Outcomes, outcome => Assert.True(outcome.Succeeded, outcome.FailureMessage));
            RowAcquisition fca = row.Outcomes[0].Acquisition!;
            RowAcquisition fpga = row.Outcomes[1].Acquisition!;
            Assert.Equal(100, fpga.ReferencePulses);            // 250 Hz · 0,400 s exactos
            Assert.Equal(100, fpga.UnderTestPulses);            // 252 Hz · 0,400 s
            Assert.Equal(TimeSpan.FromMilliseconds(400), fpga.GateDuration);
            Assert.True(fca.ReferencePulses >= 100, $"FCA3100: {fca.ReferencePulses}"); // la cierra el PC: nunca antes de T (más tarde con carga)
            Assert.Equal(250, fpga.ReferenceFrequencyHz!.Value, 3);
            Assert.Equal(250, fca.ReferenceFrequencyHz!.Value, 3);
            skews.Add(Math.Abs(row.StartSkewMilliseconds!.Value));
        }

        Assert.True(skews.Min() < 20, "Diferencia de arranque: " + string.Join(", ", skews));
    }

    private static async Task<(Fca3100Client Client, SimulatedFca3100TransportFactory Factory, ManualTimeProvider Clock)> ArmedFcaAsync()
    {
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var factory = new SimulatedFca3100TransportFactory(clock);
        Fca3100Client client = CreateFcaClient(factory, clock);
        await client.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        await client.ArmAsync(Fca3100Settings.Default);
        return (client, factory, clock);
    }

    private static Fca3100Client CreateFcaClient(SimulatedFca3100TransportFactory factory, TimeProvider clock) => new(
        factory,
        Options.Create(new Fca3100Options { TimeoutMilliseconds = 1000, ConnectAttempts = 1, TestGateMilliseconds = 50 }),
        clock,
        Substitute.For<IAuditLog>(),
        Substitute.For<ISessionService>(),
        NullLogger<Fca3100Client>.Instance);

    // Contador falso: registra las llamadas y falla donde se le pida.
    private sealed class FakePulseCounter(CounterKind kind, TimeProvider clock) : IPulseCounter
    {
        private readonly List<string> _calls = [];
        private int _abortCalls;

        public event EventHandler? StateChanged
        {
            add { }
            remove { }
        }

        public CounterKind Kind => kind;

        public string DisplayName => kind.ToString();

        public bool IsSimulated => true;

        public InstrumentIdentity? Identity => null;

        public bool IsReady => true;

        public string? NotReadyReason => null;

        public string? FailAt { get; init; }

        public string? ThrowUnexpectedAt { get; init; }

        public TimeSpan StartOffset { get; init; }

        public long Pulses { get; } = kind == CounterKind.Fpga ? 777 : 555;

        public IReadOnlyList<string> Calls
        {
            get
            {
                lock (_calls)
                {
                    return _calls.ToList();
                }
            }
        }

        public int AbortCalls => Volatile.Read(ref _abortCalls);

        public Task PrepareGateAsync(TimeSpan gate, CancellationToken cancellationToken)
        {
            Step("Prepare");
            return Task.CompletedTask;
        }

        public Task<CounterGateStart> StartGateAsync(CancellationToken cancellationToken)
        {
            Step("Start");
            long timestamp = clock.GetTimestamp() + (long)(StartOffset.TotalSeconds * clock.TimestampFrequency);
            return Task.FromResult(new CounterGateStart(kind, timestamp, clock.GetLocalNow(), TimeSpan.Zero));
        }

        public Task<CounterLiveCounts> ReadLiveCountsAsync(CancellationToken cancellationToken)
        {
            Step("Live");
            return Task.FromResult(new CounterLiveCounts(1, 1, TimeSpan.Zero));
        }

        public Task<CounterGateResult> CompleteGateAsync(CounterGateStart start, TimeSpan gate, CancellationToken cancellationToken)
        {
            Step("Complete");
            return Task.FromResult(new CounterGateResult(Pulses, Pulses + 1, gate, gate, 0, []));
        }

        public Task<CounterFrequencies> MeasureFrequenciesAsync(CancellationToken cancellationToken)
        {
            Step("Frequencies");
            return Task.FromResult(new CounterFrequencies(123.0, 124.0));
        }

        public Task AbortGateAsync()
        {
            Interlocked.Increment(ref _abortCalls);
            return Task.CompletedTask;
        }

        private void Step(string name)
        {
            lock (_calls)
            {
                _calls.Add(name);
            }

            if (name == FailAt)
            {
                throw new InstrumentException(InstrumentErrorKind.Communication, "Falla simulada en " + name);
            }

            if (name == ThrowUnexpectedAt)
            {
                throw new InvalidOperationException("Error de programación simulado");
            }
        }
    }
}
