using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Infrastructure.Instruments.Fpga;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>Cliente del contador FPGA contra el simulador: conexión, compuerta, mensajes espontáneos y fallos (plan §11).</summary>
public sealed class FpgaCounterClientTests : IDisposable
{
    private readonly FpgaTestRig _rig = new();

    private FpgaCounterClient Client => _rig.Client;

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task Connect_IdnFirst_ThenBncAt5VSources_AndAudits()
    {
        var states = new List<InstrumentConnectionState>();
        Client.StateChanged += (_, _) => states.Add(Client.State);

        await _rig.ConnectAsync();

        IReadOnlyList<string> sent = _rig.Transport.Received;
        Assert.Equal("*IDN?", sent[0]);
        Assert.Equal(["CH:SRC 1 1", "CH:SRC 2 3"], sent.Skip(1).Take(2));
        Assert.Equal("STAT?", sent[^1]);
        Assert.Equal(1, _rig.Transport.SourceOf(1));
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(InstrumentConnectionState.Connected, Client.State);
        Assert.Contains(InstrumentConnectionState.Connecting, states);
        Assert.Equal(FpgaMode.Auto, Client.Mode);
        Assert.Equal("CONTADOR-FPGA", Client.Identity!.Model);
        Assert.Equal("COM5", Client.PortName);
        Assert.Equal(FpgaCounterSettings.Default, Client.AppliedSettings);
        Assert.True(Client.IsSimulated);
        await _rig.Audit.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(e => e.EventType == AuditEventType.InstrumentConnected && e.Detail!.Contains("contador=FPGA; puerto=COM5")),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Connect_OtherDeviceOnThePort_ClosesWithoutSendingAnythingElse()
    {
        _rig.Factory.OnOpened = transport => transport.IdentityResponse = "Tektronix,FCA3100,SIM00001,V1.30";

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => _rig.ConnectAsync());

        Assert.Equal(InstrumentErrorKind.InvalidResponse, ex.Kind);
        Assert.Equal(["*IDN?"], _rig.Transport.Received);
        Assert.False(_rig.Transport.IsOpen);
        Assert.Equal(InstrumentConnectionState.Error, Client.State);
        Assert.NotNull(Client.LastError);
    }

    [Fact]
    public async Task Connect_TransientFailures_RetriesWithGrowingDelay()
    {
        using var rig = new FpgaTestRig(autoAdvance: true, connectAttempts: 3);
        rig.Factory.CommunicationFailuresBeforeSuccess = 2;
        DateTimeOffset before = rig.Clock.GetUtcNow();

        await rig.ConnectAsync();

        Assert.Equal(3, rig.Factory.OpenAttempts);
        Assert.Equal(InstrumentConnectionState.Connected, rig.Client.State);
        Assert.True(rig.Clock.GetUtcNow() - before >= TimeSpan.FromSeconds(1.5)); // 0,5 s + 1 s
    }

    [Fact]
    public async Task Connect_UnknownPort_FailsWithoutRetry()
    {
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => Client.ConnectAsync("COM7", FpgaCounterSettings.Default));

        Assert.Equal(InstrumentErrorKind.NotFound, ex.Kind);
        Assert.Equal(1, _rig.Factory.OpenAttempts);
        Assert.Equal(InstrumentConnectionState.Error, Client.State);
    }

    [Fact]
    public async Task Gate_FinArrivesAtT_ExactCountsAndNineDecimals()
    {
        await _rig.ConnectAsync();
        await Client.ClearAsync();

        (long sent, TimeSpan latency) = await Client.StartGateAsync(2000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = Client.WaitForGateEndAsync(TimeSpan.FromSeconds(5));
        _rig.Clock.Advance(TimeSpan.FromSeconds(2));
        (FpgaCounts final, FpgaAlarms alarms) = await wait;

        Assert.Contains("GATE 2000 1,2", _rig.Transport.Received);
        Assert.Equal(2.000000000m, final.ElapsedSeconds);
        Assert.Equal(500, final.Channel1);   // 250 Hz · 2 s
        Assert.Equal(504, final.Channel2);   // 252 Hz · 2 s
        Assert.Equal(0, final.Channel3);
        Assert.Equal(FpgaAlarms.None, alarms);
        Assert.True(latency >= TimeSpan.Zero);
        Assert.Equal(0, sent);
    }

    [Fact]
    public async Task Gate_FinArrivesBeforeWaiting_IsNotLost()
    {
        await _rig.ConnectAsync();

        await Client.StartGateAsync(1000);
        _rig.Clock.Advance(TimeSpan.FromSeconds(1));
        await FpgaTestRig.WaitUntilAsync(() => _rig.Transport.MeasurementState == FpgaMeasurementState.Finished, "la compuerta simulada termina");
        await Task.Delay(300); // el hilo lector ya entregó el !FIN antes de que alguien lo espere

        (FpgaCounts final, _) = await Client.WaitForGateEndAsync(TimeSpan.FromSeconds(5)).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(250, final.Channel1);
        Assert.DoesNotContain("FINAL?", _rig.Transport.Received);
    }

    [Fact]
    public async Task Gate_FinLost_RecoveredWithFinalQuery()
    {
        await _rig.ConnectAsync();
        _rig.Transport.DropNextFin = true;

        await Client.StartGateAsync(1000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = Client.WaitForGateEndAsync(TimeSpan.FromSeconds(3));
        _rig.Clock.Advance(TimeSpan.FromSeconds(1));
        _rig.Clock.Advance(TimeSpan.FromSeconds(2));
        (FpgaCounts final, _) = await wait;

        Assert.Equal(1.000000000m, final.ElapsedSeconds);
        Assert.Equal(250, final.Channel1);
        Assert.Equal(252, final.Channel2);
        Assert.Contains("FINAL?", _rig.Transport.Received);
    }

    [Fact]
    public async Task Gate_NoFinAndStillCounting_TimesOut()
    {
        await _rig.ConnectAsync();

        await Client.StartGateAsync(10_000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = Client.WaitForGateEndAsync(TimeSpan.FromSeconds(1));
        _rig.Clock.Advance(TimeSpan.FromSeconds(1));

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => wait);
        Assert.Equal(InstrumentErrorKind.Timeout, ex.Kind);
    }

    [Fact]
    public async Task StartGate_ManualMode_Err3_IsInvalidState_AndModeBecomesManual()
    {
        await _rig.ConnectAsync();
        _rig.Transport.SetMode(FpgaMode.Manual);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => Client.StartGateAsync(1000));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Contains("MANUAL", ex.Message, StringComparison.Ordinal);
        Assert.Equal(FpgaMode.Manual, Client.Mode);
        Assert.Equal(InstrumentConnectionState.Connected, Client.State);
    }

    [Fact]
    public async Task Gate_SelectorMovedToManualMidGate_InvalidatesTheReading()
    {
        await _rig.ConnectAsync();
        await Client.StartGateAsync(5000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = Client.WaitForGateEndAsync(TimeSpan.FromSeconds(8));

        _rig.Transport.SetMode(FpgaMode.Manual);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => wait);
        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(FpgaMode.Manual, Client.Mode);
    }

    [Fact]
    public async Task Gate_AlarmDuringGate_IsReportedWithTheFinalCount()
    {
        await _rig.ConnectAsync();
        await Client.StartGateAsync(1000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = Client.WaitForGateEndAsync(TimeSpan.FromSeconds(5));

        _rig.Transport.RaiseAlarm(FpgaAlarms.SignalLoss);
        _rig.Clock.Advance(TimeSpan.FromSeconds(1));
        (_, FpgaAlarms alarms) = await wait;

        Assert.Equal(FpgaAlarms.SignalLoss, alarms);
        Assert.Equal(FpgaAlarms.SignalLoss, Client.Alarms);
    }

    [Fact]
    public async Task PortLost_WhileIdle_GoesToErrorAndClosesThePort()
    {
        await _rig.ConnectAsync();

        _rig.Transport.IsPortLost = true;
        await FpgaTestRig.WaitUntilAsync(() => Client.State == InstrumentConnectionState.Error, "el hilo lector detecta el USB desenchufado");

        Assert.Contains("USB", Client.LastError, StringComparison.Ordinal);
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => Client.ReadCountsAsync());
        Assert.Equal(InstrumentErrorKind.Communication, ex.Kind);
        Assert.Null(Client.PortName);
    }

    [Fact]
    public async Task PortLost_DuringGate_FailsTheWait()
    {
        await _rig.ConnectAsync();
        await Client.StartGateAsync(5000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = Client.WaitForGateEndAsync(TimeSpan.FromSeconds(8));

        _rig.Transport.IsPortLost = true;

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => wait);
        Assert.Equal(InstrumentErrorKind.Communication, ex.Kind);
    }

    [Fact]
    public async Task NoResponse_TimesOut_ClosesTheConnection()
    {
        using var rig = new FpgaTestRig(timeoutMilliseconds: 200);
        await rig.ConnectAsync();
        rig.Transport.SwallowResponses = true;

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => rig.Client.ReadStatusAsync());

        Assert.Equal(InstrumentErrorKind.Timeout, ex.Kind);
        Assert.Equal(InstrumentConnectionState.Error, rig.Client.State);
        Assert.False(rig.Transport.IsOpen);
    }

    [Fact]
    public async Task OneCommandAtATime_UnderConcurrency()
    {
        await _rig.ConnectAsync();
        _rig.Transport.ResponseLatency = TimeSpan.FromMilliseconds(5);

        FpgaStatus[] results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => Client.ReadStatusAsync())));

        Assert.All(results, status => Assert.Equal(FpgaMode.Auto, status.Mode));
        Assert.False(_rig.Transport.OverlapDetected);
    }

    [Fact]
    public async Task FrequencyWithoutChannel_ReadsFourLines()
    {
        await _rig.ConnectAsync();

        IReadOnlyList<FpgaFrequency> all = await Client.MeasureAllFrequenciesAsync();

        Assert.Equal([1, 2, 3, 4], all.Select(frequency => frequency.Channel));
        Assert.Equal(250, all[0].Hz!.Value, 3);
        Assert.Equal(252, all[1].Hz!.Value, 3);
        Assert.Null(all[2].Hz); // C3 en la fuente 6 de encendido: sin señal (NAN)
        FpgaFrequency one = await Client.MeasureFrequencyAsync(2);
        Assert.Equal(252, one.Hz!.Value, 3);
    }

    [Fact]
    public async Task ReadChannel_ReportsTheBoardConfiguration()
    {
        await _rig.ConnectAsync();

        FpgaChannelSettings channel = await Client.ReadChannelAsync(1);

        Assert.Equal(new FpgaChannelSettings(1, Fca3100Settings.ReferenceRole, 1, FpgaEdge.Rising, FpgaNoiseFilter.RecommendedCycles), channel);
    }

    [Fact]
    public async Task Connect_ResendsTheFilter_BecauseTheBoardDoesNotKeepIt()
    {
        await _rig.ConnectAsync();
        _rig.Transport.PowerCycle();
        Assert.Equal(0, _rig.Transport.FilterOf(1));

        await Client.DisconnectAsync();
        await _rig.ConnectAsync();

        Assert.Equal(20, _rig.Transport.FilterOf(1));
        Assert.Equal(20, _rig.Transport.FilterOf(2));
    }

    [Fact]
    public async Task ApplyChannel_ConfiguresOnlyThatChannel_AndKeepsAppliedSettings()
    {
        await _rig.ConnectAsync();

        await Client.ApplyChannelAsync(new FpgaChannelSettings(2, "IBP", 1, FpgaEdge.Rising, 0));

        Assert.Equal(1, _rig.Transport.SourceOf(2));
        Assert.Equal(0, _rig.Transport.FilterOf(2));
        Assert.Equal(20, _rig.Transport.FilterOf(1));
        Assert.Equal(FpgaCounterSettings.Default, Client.AppliedSettings);
    }

    [Fact]
    public async Task ApplyChannel_OutOfRange_IsRefusedWithoutSending()
    {
        await _rig.ConnectAsync();
        int before = _rig.Transport.Received.Count;

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => Client.ApplyChannelAsync(new FpgaChannelSettings(1, "P", 1, FpgaEdge.Rising, 300)));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(before, _rig.Transport.Received.Count);
    }

    [Fact]
    public async Task Simulator_Rst_RestoresV13DefaultsAndClearsTheFilter()
    {
        await _rig.ConnectAsync(FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { Source = 5 } });

        _rig.Transport.WriteLine("*RST");

        Assert.Equal(1, _rig.Transport.SourceOf(1));
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(0, _rig.Transport.FilterOf(1));
        Assert.Equal(0, _rig.Transport.FilterOf(2));
    }

    [Fact]
    public async Task Disconnect_DuringGate_SendsClr_AndAudits()
    {
        await _rig.ConnectAsync();
        await Client.StartGateAsync(5000);
        SimulatedFpgaTransport transport = _rig.Transport;

        await Client.DisconnectAsync();

        Assert.Equal("CLR", transport.Received[^1]);
        Assert.False(transport.IsOpen);
        Assert.Equal(InstrumentConnectionState.Disconnected, Client.State);
        await _rig.Audit.Received(1).WriteAsync(Arg.Is<AuditEvent>(e => e.EventType == AuditEventType.InstrumentDisconnected), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Operations_WithoutConnection_AreInvalidState()
    {
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => Client.ReadStatusAsync());

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        await Assert.ThrowsAsync<InstrumentException>(() => Client.WaitForGateEndAsync(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task ApplySettings_DuringGate_Refused()
    {
        await _rig.ConnectAsync();
        await Client.StartGateAsync(5000);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => Client.ApplySettingsAsync(FpgaCounterSettings.Default));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
    }
}
