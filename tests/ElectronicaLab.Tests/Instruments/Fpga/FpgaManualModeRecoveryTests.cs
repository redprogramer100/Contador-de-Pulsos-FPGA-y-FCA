using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Tests.Wizard;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>
/// QA6-002 y QA6-007: el selector en MANUAL durante una compuerta no deja la placa bloqueada («medición en curso») y la
/// siguiente fila se puede preparar al volver a AUTO. Cliente real sobre el simulador v1.3 o cliente falso; nunca un puerto real.
/// </summary>
public sealed class FpgaManualModeRecoveryTests : IDisposable
{
    private readonly FpgaTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task ModeMessageManual_DuringAGate_ForgetsTheGate_AndChannelCommandsAreAccepted()
    {
        // Arrange
        await _rig.ConnectAsync();
        await _rig.Client.ClearAsync();
        await _rig.Client.StartGateAsync(10_000);
        Task<(FpgaCounts, FpgaAlarms)> wait = _rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(13));
        Assert.True(_rig.Client.IsGateOpen);

        // Act
        _rig.Transport.SetMode(FpgaMode.Manual);
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => wait.WaitAsync(TimeSpan.FromSeconds(5)));

        // Assert: la lectura no vale, la compuerta se olvida y los CH: se admiten en MAN (guía §3.5)
        Assert.Contains("MANUAL", ex.Message, StringComparison.Ordinal);
        Assert.False(_rig.Client.IsGateOpen);
        await _rig.Client.ApplySettingsAsync(FpgaCounterSettings.Default);
        Assert.Equal(InstrumentConnectionState.Connected, _rig.Client.State);
    }

    [Fact]
    public async Task ClearInManualMode_Err3_LeavesNoGateOpen()
    {
        // Arrange: compuerta abierta y selector en MAN (el ERR 3 también olvida la compuerta, por si se perdiera el !MODO)
        await _rig.ConnectAsync();
        await _rig.Client.ClearAsync();
        await _rig.Client.StartGateAsync(10_000);
        _ = _rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(13)).ContinueWith(task => task.Exception, TaskScheduler.Default);
        _rig.Transport.SetMode(FpgaMode.Manual);

        // Act: el CLR responde ERR 3
        await Assert.ThrowsAsync<InstrumentException>(() => _rig.Client.ClearAsync());

        // Assert
        Assert.Equal(FpgaMode.Manual, _rig.Client.Mode);
        Assert.False(_rig.Client.IsGateOpen);
    }

    [Fact]
    public async Task FilterTestInterruptedByManual_ThenBackToAuto_NextRowCanBePreparedWithTheSavedInputs()
    {
        // Arrange: QA6-002 completo: MAN a mitad de «Probar filtro» y vuelta a AUTO
        await _rig.ConnectAsync();
        var runner = new FpgaFilterTestRunner(_rig.Client);
        Task<FpgaFilterTestResult> run = runner.RunAsync(TimeSpan.FromSeconds(10), null, CancellationToken.None);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Any(command => command.StartsWith("GATE ", StringComparison.Ordinal)), "se abre la compuerta");
        _rig.Transport.SetMode(FpgaMode.Manual);
        FpgaFilterTestResult result = await run.WaitAsync(TimeSpan.FromSeconds(10));
        _rig.Transport.SetMode(FpgaMode.Auto);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Client.Mode == FpgaMode.Auto, "llega !MODO AUTO");

        // Act: la placa sigue contando la compuerta del firmware; la fila nueva manda CLR y se prepara
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock);
        await counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        await counter.StartGateAsync(CancellationToken.None);

        // Assert
        Assert.True(result.Restore.Verified, result.Describe());
        Assert.Equal(1, _rig.Transport.SourceOf(1));
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(20, _rig.Transport.FilterOf(1));
        Assert.Equal(20, _rig.Transport.FilterOf(2));
        Assert.True(_rig.Client.IsGateOpen);
    }

    [Fact]
    public async Task PrepareGate_BoardDiffers_SendsClrBeforeReapplying()
    {
        // Arrange: placa con CH2 en la entrada del patrón
        await _rig.ConnectAsync();
        await _rig.Client.ApplyChannelAsync(FpgaCounterSettings.Default.UnderTest with { Source = 1 });
        int before = _rig.Transport.Received.Count;
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock);

        // Act
        await counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None);

        // Assert
        List<string> sent = _rig.Transport.Received.Skip(before).ToList();
        Assert.Equal(["STAT?", "CH? 1", "CH? 2", "CLR", "ALM:CLR"], sent.Take(5));
        Assert.True(sent.IndexOf("CLR") < sent.IndexOf("CH:SRC 2 3"), string.Join(" | ", sent));
        Assert.Equal(3, _rig.Transport.SourceOf(2));
    }

    [Fact]
    public async Task PrepareGate_SelectorMovesToManualBeforeClr_ExplainsWhatToDo()
    {
        // Arrange: STAT? dice AUTO, pero el CLR llega ya en MAN (ERR 3)
        IFpgaCounterClient client = Substitute.For<IFpgaCounterClient>();
        client.AppliedSettings.Returns(FpgaCounterSettings.Default);
        client.ReadStatusAsync(default).ReturnsForAnyArgs(new FpgaStatus(FpgaMeasurementState.Idle, FpgaMode.Auto, [1, 2], 0m, 0, FpgaAlarms.None));
        client.ReadChannelAsync(1, default).ReturnsForAnyArgs(call => call.Arg<int>() == 1 ? FpgaCounterSettings.Default.Reference : FpgaCounterSettings.Default.UnderTest);
        client.ClearAsync(default).ReturnsForAnyArgs(Task.FromException(new InstrumentException(InstrumentErrorKind.InvalidState, "ERR 3")));
        client.Mode.Returns(FpgaMode.Manual);
        var counter = new FpgaPulseCounter(client, TimeProvider.System);

        // Act
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None));

        // Assert
        Assert.StartsWith("El selector del contador FPGA pasó a MANUAL", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ponlo en AUTO y vuelve a pulsar Iniciar", ex.Message, StringComparison.Ordinal);
        await client.DidNotReceiveWithAnyArgs().ApplySettingsAsync(default!, default);
    }

    [Fact]
    public void AcquisitionPage_OpensTheFpgaPanelTellingWhetherItIsMeasuring()
    {
        // QA6-007: igual que el FCA3100, el panel recibe el estado de la medición de la página.
        using var context = new WizardTestContext();

        context.Page.OpenFpgaSettingsCommand.Execute(null);

        context.Windows.Received(1).ShowFpgaConnectionDialog(false);
    }
}
