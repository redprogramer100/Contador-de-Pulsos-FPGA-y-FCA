using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Secuencia de una fila contra el simulador SCPI y un reloj falso: conteo A+B durante T con lecturas en vivo, cierre,
/// y después frecuencia de A y de B. Deterministas: el reloj solo avanza con las esperas.
/// </summary>
public sealed class Fca3100RowAcquirerTests : IDisposable
{
    private readonly ManualTimeProvider _clock = new() { AutoAdvanceTimers = true };
    private readonly SimulatedFca3100TransportFactory _factory;
    private readonly Fca3100Client _client;
    private readonly Fca3100RowAcquirer _acquirer;

    public Fca3100RowAcquirerTests()
    {
        _factory = new SimulatedFca3100TransportFactory(_clock);
        _client = new Fca3100Client(
            _factory,
            Options.Create(new Fca3100Options { TimeoutMilliseconds = 1000, ConnectAttempts = 1, TestGateMilliseconds = 50 }),
            _clock,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<Fca3100Client>.Instance);
        _acquirer = new Fca3100RowAcquirer(_client, _clock);
    }

    private SimulatedFca3100Transport Transport => _factory.LastOpened!;

    public void Dispose() => _client.Dispose();

    private async Task ConnectAndArmAsync()
    {
        await _client.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        await _client.ArmAsync(Fca3100Settings.Default);
    }

    [Fact]
    public async Task Acquire_CountsDuringGate_ThenMeasuresFrequencyOfAAndB()
    {
        await ConnectAndArmAsync();
        var progress = new List<RowProgress>();

        RowAcquisition row = await _acquirer.AcquireAsync(TimeSpan.FromSeconds(2), progress.Add, CancellationToken.None);

        // 250 Hz y 252 Hz del simulador durante 2 s exactos de reloj falso.
        Assert.Equal(500, row.ReferencePulses);
        Assert.Equal(504, row.UnderTestPulses);
        Assert.Equal(TimeSpan.FromSeconds(2), row.GateDuration);
        Assert.Equal(250, row.ReferenceFrequencyHz!.Value, 6);
        Assert.Equal(252, row.UnderTestFrequencyHz!.Value, 6);
        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
        Assert.Equal(Fca3100Mode.Totalize, _client.ArmedSettings!.Mode);
    }

    [Fact]
    public async Task Acquire_ReportsLiveProgressAboutEveryHalfSecond()
    {
        await ConnectAndArmAsync();
        var progress = new List<RowProgress>();

        await _acquirer.AcquireAsync(TimeSpan.FromSeconds(2), progress.Add, CancellationToken.None);

        // Lecturas en vivo a 0,5 / 1,0 / 1,5 s y la final a 2 s.
        Assert.Equal(4, progress.Count);
        Assert.Equal([125L, 250L, 375L, 500L], progress.Select(item => item.ReferencePulses));
        Assert.Equal(TimeSpan.FromSeconds(1.5), progress[0].Remaining);
        Assert.Equal(TimeSpan.Zero, progress[^1].Remaining);
    }

    [Fact]
    public async Task Acquire_SendsGateOnPollGateOffAndFrequencyCommandsInOrder()
    {
        await ConnectAndArmAsync();
        Transport.Received.Clear();

        await _acquirer.AcquireAsync(TimeSpan.FromSeconds(1), null, CancellationToken.None);

        List<string> sent = Transport.Received;
        int gateOn = sent.IndexOf("TOT:GATE ON");
        int poll = sent.IndexOf("FETC:ARR? -1", gateOn);
        int gateOff = sent.IndexOf("TOT:GATE OFF", gateOn);
        int frequencyA = sent.FindIndex(command => command.StartsWith("CONF:FREQ", StringComparison.Ordinal) && command.Contains("@1", StringComparison.Ordinal));
        int frequencyB = sent.FindIndex(command => command.StartsWith("CONF:FREQ", StringComparison.Ordinal) && command.Contains("@2", StringComparison.Ordinal));
        Assert.True(gateOn >= 0 && poll > gateOn && gateOff > poll, string.Join(" | ", sent));
        Assert.True(frequencyA > gateOff && frequencyB > frequencyA, string.Join(" | ", sent));
        Assert.StartsWith("CONF:TOT", sent.Last(command => command.StartsWith("CONF:", StringComparison.Ordinal)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Acquire_Cancelled_ClosesGateAndThrows()
    {
        await ConnectAndArmAsync();
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _acquirer.AcquireAsync(TimeSpan.FromSeconds(10), progress => cancellation.Cancel(), cancellation.Token));

        Assert.False(Transport.IsGateOpen);
        Assert.Equal(InstrumentConnectionState.Armed, _client.State);
    }

    [Fact]
    public async Task Acquire_CableUnpluggedMidGate_ThrowsInstrumentException_AndClientGoesToError()
    {
        await ConnectAndArmAsync();

        await Assert.ThrowsAsync<InstrumentException>(() =>
            _acquirer.AcquireAsync(TimeSpan.FromSeconds(10), progress => Transport.IsUnplugged = true, CancellationToken.None));

        Assert.Equal(InstrumentConnectionState.Error, _client.State);
    }

    [Fact]
    public async Task Acquire_NotArmed_ThrowsInvalidState()
    {
        await _client.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _acquirer.AcquireAsync(TimeSpan.FromSeconds(1), null, CancellationToken.None));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
    }

    [Fact]
    public async Task Acquire_NoSignal_FrequencyIsNull()
    {
        await ConnectAndArmAsync();
        Transport.NoSignal = true;

        RowAcquisition row = await _acquirer.AcquireAsync(TimeSpan.FromSeconds(1), null, CancellationToken.None);

        Assert.Null(row.ReferenceFrequencyHz);
        Assert.Null(row.UnderTestFrequencyHz);
    }
}
