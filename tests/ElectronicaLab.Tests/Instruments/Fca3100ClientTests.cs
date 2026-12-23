using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Visa;
using ElectronicaLab.Infrastructure.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Instruments;

/// <summary>Cliente FCA3100 contra el simulador SCPI (no hay equipo real durante las pruebas).</summary>
public sealed class Fca3100ClientTests : IDisposable
{
    private const string Resource = SimulatedFca3100Transport.SimulatedResource;
    private readonly SimulatedFca3100TransportFactory _factory = new(TimeProvider.System);
    private readonly IAuditLog _audit = Substitute.For<IAuditLog>();
    private readonly Fca3100Client _client;

    public Fca3100ClientTests()
    {
        _client = CreateClient(_factory);
    }

    private SimulatedFca3100Transport Transport => _factory.LastOpened!;

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task Find_ReturnsOnlyTektronixInstruments()
    {
        IReadOnlyList<string> found = await _client.FindInstrumentsAsync();

        Assert.Equal([Resource], found);
    }

    [Fact]
    public async Task Connect_ReadsIdentity_ClearsStatus_AndAudits()
    {
        var states = new List<InstrumentConnectionState>();
        _client.StateChanged += (_, _) => states.Add(_client.State);

        InstrumentIdentity identity = await _client.ConnectAsync(Resource);

        Assert.Equal("FCA3100", identity.Model);
        Assert.Equal("SIM00001", identity.SerialNumber);
        Assert.Equal(InstrumentConnectionState.Connected, _client.State);
        Assert.Equal([InstrumentConnectionState.Connecting, InstrumentConnectionState.Connected], states);
        Assert.Equal(["*CLS", "*IDN?"], Transport.Received);
        await _audit.Received(1).WriteAsync(Arg.Is<AuditEvent>(e => e.EventType == AuditEventType.InstrumentConnected && e.Detail!.Contains("SIM00001")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Connect_UnknownResource_FailsWithoutRetry_AndShowsError()
    {
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _client.ConnectAsync("USB0::0x0699::0x3001::NOPE::INSTR"));

        Assert.Equal(InstrumentErrorKind.NotFound, ex.Kind);
        Assert.Equal(1, _factory.OpenAttempts);
        Assert.Equal(InstrumentConnectionState.Error, _client.State);
        Assert.NotNull(_client.LastError);
    }

    [Fact]
    public async Task Connect_TransientFailure_RetriesAndSucceeds()
    {
        var flaky = new FlakyFactory(_factory, failures: 2);
        using Fca3100Client client = CreateClient(flaky);

        await client.ConnectAsync(Resource);

        Assert.Equal(3, flaky.Attempts);
        Assert.Equal(InstrumentConnectionState.Connected, client.State);
    }

    [Fact]
    public async Task Arm_Defaults_LeavesTotalizeArmedWithGateClosed_AndChecksErrorQueue()
    {
        await _client.ConnectAsync(Resource);

        await _client.ArmAsync(Fca3100Settings.Default);

        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
        Assert.Equal(Fca3100Settings.Default, _client.ArmedSettings);
        Assert.Contains("CONF:TOT:CONT (@1),(@2)", Transport.Received);
        Assert.Equal("SYST:ERR?", Transport.Received[^1]);
        Assert.False(Transport.IsGateOpen);
    }

    [Fact]
    public async Task Arm_InstrumentRejectsCommand_ReportsErrorAndIsNotArmed()
    {
        await _client.ConnectAsync(Resource);
        Transport.RejectCommandStartingWith = "INP2:LEV";

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _client.ArmAsync(Fca3100Settings.Default));

        Assert.Equal(InstrumentErrorKind.InstrumentRejected, ex.Kind);
        Assert.Contains("-222", ex.Message, StringComparison.Ordinal);
        Assert.Equal(InstrumentConnectionState.Error, _client.State);
        Assert.Null(_client.ArmedSettings);
        Assert.False(Transport.IsDisposed);

        // Se puede corregir y volver a armar sin reconectar.
        Transport.RejectCommandStartingWith = null;
        await _client.ArmAsync(Fca3100Settings.Default);
        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
    }

    [Fact]
    public async Task Arm_InvalidSettings_IsRejectedBeforeSendingAnything()
    {
        await _client.ConnectAsync(Resource);
        int sent = Transport.Received.Count;
        Fca3100Settings invalid = Fca3100Settings.Default with { ChannelA = Fca3100Settings.Default.ChannelA with { TriggerLevelVolts = 7 } };

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _client.ArmAsync(invalid));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(sent, Transport.Received.Count);
    }

    [Fact]
    public async Task TestRead_Totalize_CountsAAndB_ClosesGate_AndRearms()
    {
        await _client.ConnectAsync(Resource);
        await _client.ArmAsync(Fca3100Settings.Default);

        Fca3100TestReading reading = await _client.TestReadAsync();

        Assert.Equal(Fca3100Mode.Totalize, reading.Mode);
        Assert.True(reading.PulsesA > 0 && reading.PulsesB > 0);
        Assert.False(Transport.IsGateOpen);
        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
        int gateOn = Transport.Received.IndexOf("TOT:GATE ON");
        Assert.True(Transport.Received.IndexOf("FETC:ARR? -1") > gateOn);
        Assert.Equal("CONF:TOT:CONT (@1),(@2)", Transport.Received.Skip(gateOn).First(c => c.StartsWith("CONF", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task TestRead_Frequency_ReadsSelectedChannel()
    {
        await _client.ConnectAsync(Resource);
        await _client.ArmAsync(Fca3100Settings.Default with { Mode = Fca3100Mode.Frequency, FrequencyInput = CounterInput.B });

        Fca3100TestReading reading = await _client.TestReadAsync();

        Assert.Equal(252, reading.FrequencyHz);
        Assert.Equal(CounterInput.B, reading.FrequencyInput);
        Assert.Contains("CONF:FREQ (@2)", Transport.Received);
    }

    [Fact]
    public async Task TestRead_Frequency_NoSignal_GivesClearMessage_AndStaysArmed()
    {
        await _client.ConnectAsync(Resource);
        await _client.ArmAsync(Fca3100Settings.Default with { Mode = Fca3100Mode.Frequency });
        Transport.NoSignal = true;

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _client.TestReadAsync());

        Assert.Contains("No se midió ninguna señal en el canal A", ex.Message, StringComparison.Ordinal);
        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
        Assert.False(Transport.IsDisposed);
    }

    [Fact]
    public async Task TestRead_WithoutArming_IsInvalidState()
    {
        await _client.ConnectAsync(Resource);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _client.TestReadAsync());

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(InstrumentConnectionState.Connected, _client.State);
    }

    [Fact]
    public async Task TestRead_CancelledDuringGate_StillClosesGate()
    {
        using Fca3100Client client = CreateClient(_factory, gateMilliseconds: 10_000);
        await client.ConnectAsync(Resource);
        await client.ArmAsync(Fca3100Settings.Default);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.TestReadAsync(cts.Token));

        Assert.False(Transport.IsGateOpen);
        Assert.Equal("TOT:GATE OFF", Transport.Received[^1]);
    }

    [Fact]
    public async Task CableUnplugged_ClosesSession_GoesToError_AndReconnectWorks()
    {
        await _client.ConnectAsync(Resource);
        SimulatedFca3100Transport first = Transport;
        first.IsUnplugged = true;

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _client.ArmAsync(Fca3100Settings.Default));

        Assert.Equal(InstrumentErrorKind.Communication, ex.Kind);
        Assert.Equal(InstrumentConnectionState.Error, _client.State);
        Assert.True(first.IsDisposed);
        Assert.Null(_client.ResourceName);

        await _client.ConnectAsync(Resource);
        await _client.ArmAsync(Fca3100Settings.Default);
        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
    }

    [Fact]
    public async Task Disconnect_ClosesGate_ClosesSession_AndAudits()
    {
        await _client.ConnectAsync(Resource);
        await _client.ArmAsync(Fca3100Settings.Default);

        await _client.DisconnectAsync();

        Assert.Equal("TOT:GATE OFF", Transport.Received[^1]);
        Assert.True(Transport.IsDisposed);
        Assert.Equal(InstrumentConnectionState.Disconnected, _client.State);
        Assert.Null(_client.Identity);
        await _audit.Received(1).WriteAsync(Arg.Is<AuditEvent>(e => e.EventType == AuditEventType.InstrumentDisconnected), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Disconnect_WhenNotConnected_DoesNothing()
    {
        await _client.DisconnectAsync();

        Assert.Equal(InstrumentConnectionState.Disconnected, _client.State);
        await _audit.DidNotReceiveWithAnyArgs().WriteAsync(default!, default);
    }

    [Fact]
    public async Task Dispose_NeverLeavesSessionOpen()
    {
        await _client.ConnectAsync(Resource);

        _client.Dispose();

        Assert.True(Transport.IsDisposed);
    }

    [Fact]
    public async Task CommandLog_ContainsSentAndReceived()
    {
        var log = new List<ScpiLogEntry>();
        _client.CommandLogged += (_, entry) => log.Add(entry);

        await _client.ConnectAsync(Resource);

        Assert.Contains(log, e => e.Direction == ScpiDirection.Sent && e.Text == "*IDN?");
        Assert.Contains(log, e => e.Direction == ScpiDirection.Received && e.Text.StartsWith("Tektronix", StringComparison.Ordinal));
    }

    private Fca3100Client CreateClient(IScpiTransportFactory factory, int gateMilliseconds = 50) => new(
        factory,
        Options.Create(new Fca3100Options { TimeoutMilliseconds = 1000, ConnectAttempts = 3, TestGateMilliseconds = gateMilliseconds }),
        new ZeroDelayTimeProvider(),
        _audit,
        Substitute.For<ISessionService>(),
        NullLogger<Fca3100Client>.Instance);

    /// <summary>Reloj real salvo que las esperas de reintento se acortan (la compuerta usa TestGateMilliseconds).</summary>
    private sealed class ZeroDelayTimeProvider : TimeProvider
    {
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            TimeProvider.System.CreateTimer(callback, state, dueTime >= TimeSpan.FromMilliseconds(500) && dueTime <= TimeSpan.FromSeconds(4) && dueTime.TotalMilliseconds % 500 == 0 ? TimeSpan.Zero : dueTime, period);
    }

    /// <summary>Falla con tiempo agotado las primeras N veces y después abre el simulador.</summary>
    private sealed class FlakyFactory(SimulatedFca3100TransportFactory inner, int failures) : IScpiTransportFactory
    {
        public int Attempts { get; private set; }

        public bool IsSimulated => true;

        public IReadOnlyList<string> FindResources(string expression) => inner.FindResources(expression);

        public IScpiTransport Open(string resourceName, TimeSpan timeout)
        {
            Attempts++;
            return Attempts <= failures
                ? throw new InstrumentException(InstrumentErrorKind.Timeout, "Sin respuesta (simulado).")
                : inner.Open(resourceName, timeout);
        }
    }
}
