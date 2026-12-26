using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Tests.Instruments.Fpga;

namespace ElectronicaLab.Tests.Qa.Iteration6;

/// <summary>
/// QA6: ataque a «Probar filtro» (FpgaFilterTestRunner). Lo que importa para la calidad de la calibración: pase lo que pase
/// (fallo en cada paso, cancelación en cada paso, excepción inesperada, USB perdido, MAN, ocupado, apagado de la placa), se
/// intenta restaurar la configuración guardada y, si la placa quedara mal, la siguiente fila la corrige con CH? antes de medir.
/// Nunca se abre un puerto real: cliente falso (NSubstitute) o cliente real sobre el simulador v1.3.
/// </summary>
public sealed class Qa6FilterTestAdversarialTests : IDisposable
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    private readonly FpgaTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    // ---------------- Cliente falso: fallo inyectado en cada paso de la medición ----------------

    /// <summary>Pasos de la medición en orden: 0 CH unfiltered, 1 CH filtered, 2 CLR, 3 GATE, 4 espera del !FIN.</summary>
    public static TheoryData<int, string> StepFaults()
    {
        var data = new TheoryData<int, string>();
        foreach (int step in new[] { 0, 1, 2, 3, 4 })
        {
            foreach (string kind in new[] { "instrument", "cancel", "disposed", "invalidop" })
            {
                data.Add(step, kind);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(StepFaults))]
    public async Task RunAsync_FaultAtEachStep_AlwaysRestoresSavedSettingsWithoutUserToken(int step, string kind)
    {
        // Arrange
        var fake = new FakeBoard(failAtStep: step, fault: kind);
        var runner = new FpgaFilterTestRunner(fake.Client);
        using var cancellation = new CancellationTokenSource();

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, cancellation.Token);

        // Assert: estado correcto, restauración con CancellationToken.None, placa igual a lo guardado y verificada
        Assert.Equal(kind == "cancel" ? FpgaFilterTestStatus.Cancelled : FpgaFilterTestStatus.Failed, result.Status);
        await fake.Client.Received(1).ApplySettingsAsync(fake.Saved, CancellationToken.None);
        Assert.True(result.Restore.Verified);
        Assert.Equal(fake.Saved.Reference, fake.Board[1]);
        Assert.Equal(fake.Saved.UnderTest, fake.Board[2]);
        if (step == 4)
        {
            // La compuerta estaba abierta: CLR antes de restaurar.
            await fake.Client.Received(2).ClearAsync(Arg.Any<CancellationToken>());
            await fake.Client.Received(1).ClearAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task RunAsync_UnexpectedExceptionAtStep_PropagatesButRestoresFirst(int step)
    {
        // Arrange
        var fake = new FakeBoard(failAtStep: step, fault: "unexpected");
        var runner = new FpgaFilterTestRunner(fake.Client);

        // Act
        await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(Duration, null, CancellationToken.None));

        // Assert
        await fake.Client.Received(1).ApplySettingsAsync(fake.Saved, CancellationToken.None);
        Assert.Equal(fake.Saved.UnderTest, fake.Board[2]);
    }

    [Fact]
    public async Task RunAsync_RestoreRejectedBusy_ReportsNotVerifiedAndWarnsUser()
    {
        // Arrange: ERR 4 (ocupado) al restaurar
        var fake = new FakeBoard(failAtStep: -1, fault: "none")
        {
            RestoreFault = new InstrumentException(InstrumentErrorKind.InstrumentRejected, "El contador FPGA ya está midiendo (ERR 4: ocupado)."),
        };
        var runner = new FpgaFilterTestRunner(fake.Client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None);

        // Assert
        Assert.False(result.Restore.Verified);
        Assert.Contains("ATENCIÓN", result.Describe(), StringComparison.Ordinal);
        Assert.Contains("restaurado=no", result.AuditDetail(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_BoardIgnoresRestore_ChQueryDetectsIt()
    {
        // Arrange: la placa responde OK pero no aplica (CH? sigue con CH2 en la fuente del patrón)
        var fake = new FakeBoard(failAtStep: -1, fault: "none") { IgnoreRestore = true };
        var runner = new FpgaFilterTestRunner(fake.Client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None);

        // Assert: la placa no quedó como lo guardado (con dos pasadas, la última deja C1 en la entrada del IBP) y CH? lo detecta
        Assert.NotEqual(fake.Saved.Reference, fake.Board[1]);
        Assert.False(result.Restore.Verified);
        Assert.Contains("CH?", result.Restore.Problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_UnexpectedExceptionDuringRestore_DoesNotHangAndPropagates()
    {
        // Arrange
        var fake = new FakeBoard(failAtStep: -1, fault: "none") { RestoreFault = new TimeoutException("restauración") };
        var runner = new FpgaFilterTestRunner(fake.Client);

        // Act / Assert: se intenta dos veces (camino normal y finally) y se propaga, sin colgarse
        await Assert.ThrowsAsync<TimeoutException>(() => runner.RunAsync(Duration, null, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(5));
        await fake.Client.Received(2).ApplySettingsAsync(fake.Saved, CancellationToken.None);
    }

    // ---------------- Cliente real + simulador v1.3 ----------------

    [Fact]
    public async Task RunAsync_WhileAnotherGateIsOpen_FailsWithoutTouchingChannelsOrTheGate()
    {
        // Arrange: hay una compuerta abierta (otra operación midiendo)
        await _rig.ConnectAsync();
        await _rig.Client.ClearAsync();
        await _rig.Client.StartGateAsync(10_000);
        int before = _rig.Transport.Received.Count;
        var runner = new FpgaFilterTestRunner(_rig.Client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None);

        // Assert: no se envió CH:, CLR ni GATE; la medición en curso termina bien
        IReadOnlyList<string> sent = _rig.Transport.Received.Skip(before).ToList();
        Assert.Equal(FpgaFilterTestStatus.Failed, result.Status);
        Assert.DoesNotContain(sent, command => command.StartsWith("CH:", StringComparison.Ordinal) || command == "CLR" || command.StartsWith("GATE", StringComparison.Ordinal));
        _rig.Clock.Advance(TimeSpan.FromSeconds(10));
        (FpgaCounts final, _) = await _rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2500, final.Channel1);
        Assert.True(final.Channel2 > 0);
    }

    [Fact]
    public async Task RunAsync_SelectorToManualDuringGate_FailsAndRestoresChannels()
    {
        // QA6-002: hoy FALLA. El !MODO MAN invalida la espera, pero el cliente deja _gateActive = true; el CLR de la
        // restauración da ERR 3 (MAN) y ApplySettingsAsync se niega («medición en curso»): CH2 queda en la entrada del patrón.
        // Arrange
        await _rig.ConnectAsync();
        var runner = new FpgaFilterTestRunner(_rig.Client);
        Task<FpgaFilterTestResult> run = runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();

        // Act: alguien mueve el selector a MAN a mitad de la compuerta
        _rig.Transport.SetMode(FpgaMode.Manual);
        FpgaFilterTestResult result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert: no se da por buena y CH2 vuelve al BNC2 (CH: se admite en MAN, guía §3.5)
        Assert.NotEqual(FpgaFilterTestStatus.Completed, result.Status);
        Assert.True(result.Restore.Verified, result.Describe());
        Assert.Equal(3, _rig.Transport.SourceOf(2));
        Assert.Equal(20, _rig.Transport.FilterOf(1));
    }

    [Fact]
    public async Task RunAsync_SelectorToManualDuringGate_ThenBackToAuto_NextRowIsMeasuredOnlyWithSavedInputs()
    {
        // Arrange: QA6-002, la prueba falla por MAN y la restauración se rechaza («medición en curso»)
        await _rig.ConnectAsync();
        var runner = new FpgaFilterTestRunner(_rig.Client);
        Task<FpgaFilterTestResult> run = runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();
        _rig.Transport.SetMode(FpgaMode.Manual);
        FpgaFilterTestResult result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Act: el operador vuelve a AUTO, la compuerta del firmware termina sola y se intenta medir la siguiente fila
        _rig.Transport.SetMode(FpgaMode.Auto);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Client.Mode == FpgaMode.Auto, "llega !MODO AUTO");
        _rig.Clock.Advance(Duration + FpgaFilterTestRunner.GateEndMargin + TimeSpan.FromSeconds(1));
        await Task.Delay(200);

        // Assert: o no deja medir, o mide con las entradas guardadas (nunca CH2 en la entrada del patrón)
        Assert.NotEqual(FpgaFilterTestStatus.Completed, result.Status);
        await AssertNextRowIsSafeAsync();
    }

    [Fact]
    public async Task RunAsync_BoardPowerCycledDuringGate_NextRowPreparationLeavesBoardAsSaved()
    {
        // Arrange
        await _rig.ConnectAsync();
        var runner = new FpgaFilterTestRunner(_rig.Client);
        Task<FpgaFilterTestResult> run = runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();

        // Act: apagado y encendido de la placa a mitad de la prueba (filtro a 0, sin !FIN)
        _rig.Transport.PowerCycle();
        _rig.Clock.Advance(Duration + FpgaFilterTestRunner.GateEndMargin + TimeSpan.FromSeconds(1));
        FpgaFilterTestResult result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.NotEqual(FpgaFilterTestStatus.Completed, result.Status);
        await AssertNextRowIsSafeAsync();
    }

    [Fact]
    public async Task PrepareGate_AfterFailedRestore_WithChannel2OnReferenceInput_ReappliesSavedSettings()
    {
        // Arrange: estado que dejaría una restauración fallida (CH2 en la fuente del patrón, filtros distintos)
        await _rig.ConnectAsync();
        await _rig.Client.ApplyChannelAsync(_rig.Client.AppliedSettings!.Reference with { FilterCycles = 0 });
        await _rig.Client.ApplyChannelAsync(_rig.Client.AppliedSettings.UnderTest with { Source = 1, FilterCycles = 50 });
        Assert.Equal(1, _rig.Transport.SourceOf(2));

        // Act / Assert
        await AssertNextRowIsSafeAsync();
    }

    [Fact]
    public async Task PrepareGate_OnlyFilterLostAfterPowerCycle_ReappliesFilter()
    {
        // Arrange: v1.3 vuelve a 1/3 al encender (fuentes correctas) pero con FILT=0
        await _rig.ConnectAsync();
        _rig.Transport.PowerCycle();
        Assert.Equal(0, _rig.Transport.FilterOf(1));

        // Act / Assert
        await AssertNextRowIsSafeAsync();
    }

    [Fact]
    public async Task RunAsync_PortLostDuringGate_ClientNotConnected_SoNoRowCanBeMeasuredWithWrongInput()
    {
        // Arrange
        await _rig.ConnectAsync();
        var runner = new FpgaFilterTestRunner(_rig.Client);
        Task<FpgaFilterTestResult> run = runner.RunAsync(Duration, null, CancellationToken.None);
        await WaitForGateAsync();

        // Act
        _rig.Transport.IsPortLost = true;
        _rig.Clock.Advance(Duration + FpgaFilterTestRunner.GateEndMargin + TimeSpan.FromSeconds(1));
        FpgaFilterTestResult result = await run.WaitAsync(TimeSpan.FromSeconds(10));

        // Assert: no verificado y el cliente no está «Conectado»: preparar una fila falla en vez de medir mal
        Assert.False(result.Restore.Verified);
        Assert.NotEqual(InstrumentConnectionState.Connected, _rig.Client.State);
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock);
        await Assert.ThrowsAnyAsync<Exception>(() => counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None));
    }

    [Fact]
    public async Task RunAsync_CancelledDuringRestoreWindow_RestoreStillCompletes()
    {
        // Arrange: latencia para que la cancelación llegue en la restauración
        await _rig.ConnectAsync();
        var runner = new FpgaFilterTestRunner(_rig.Client);
        using var cancellation = new CancellationTokenSource();
        Task<FpgaFilterTestResult> run = runner.RunAsync(Duration, null, cancellation.Token);
        await WaitForGateAsync();
        _rig.Clock.Advance(Duration);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Count(command => command.StartsWith("CH:SRC 2 3", StringComparison.Ordinal)) >= 2, "empieza la restauración");

        // Act
        await cancellation.CancelAsync();
        FpgaFilterTestResult result = await run;

        // Assert
        Assert.True(result.Restore.Verified);
        Assert.Equal(3, _rig.Transport.SourceOf(2));
    }

    private async Task AssertNextRowIsSafeAsync()
    {
        FpgaCounterSettings? saved = _rig.Client.AppliedSettings;
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock);
        try
        {
            await counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        }
        catch (InstrumentException ex)
        {
            LastPrepareFailure = ex.Message;

            // Aceptable: no se mide. Lo que no se admite es preparar bien con la placa mal configurada.
            return;
        }

        Assert.NotNull(saved);
        Assert.Equal(saved.Reference.Source, _rig.Transport.SourceOf(1));
        Assert.Equal(saved.UnderTest.Source, _rig.Transport.SourceOf(2));
        Assert.Equal(saved.Reference.FilterCycles, _rig.Transport.FilterOf(1));
        Assert.Equal(saved.UnderTest.FilterCycles, _rig.Transport.FilterOf(2));
    }

    /// <summary>Motivo por el que la última preparación no dejó medir (para el informe), o <c>null</c>.</summary>
    internal string? LastPrepareFailure { get; private set; }

    private Task WaitForGateAsync() =>
        FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Any(command => command.StartsWith("GATE ", StringComparison.Ordinal)), "se abre la compuerta");

    /// <summary>Placa falsa en memoria con fallo inyectable en un paso de la medición.</summary>
    private sealed class FakeBoard
    {
        private readonly int _failAtStep;
        private readonly string _fault;
        private int _step;

        public FakeBoard(int failAtStep, string fault)
        {
            _failAtStep = failAtStep;
            _fault = fault;
            Board[1] = Saved.Reference;
            Board[2] = Saved.UnderTest;
            Client.State.Returns(InstrumentConnectionState.Connected);
            Client.AppliedSettings.Returns(Saved);
            Client.Mode.Returns(FpgaMode.Auto);
            Client.ReadStatusAsync(default).ReturnsForAnyArgs(new FpgaStatus(FpgaMeasurementState.Idle, FpgaMode.Auto, [1, 2], 0m, 0, FpgaAlarms.None));
            Client.ApplyChannelAsync(default!, default).ReturnsForAnyArgs(call =>
            {
                Exception? fault = NextStep();
                if (fault is null)
                {
                    FpgaChannelSettings channel = call.Arg<FpgaChannelSettings>();
                    Board[channel.Channel] = channel;
                }

                return fault is null ? Task.CompletedTask : Task.FromException(fault);
            });
            Client.ClearAsync(default).ReturnsForAnyArgs(call =>
                call.Arg<CancellationToken>() == CancellationToken.None && _step > 2 ? Task.CompletedTask : Fail(NextStep()));
            Client.StartGateAsync(default, default).ReturnsForAnyArgs(_ =>
                NextStep() is { } fault ? Task.FromException<(long, TimeSpan)>(fault) : Task.FromResult((0L, TimeSpan.Zero)));
            Client.WaitForGateEndAsync(default, default).ReturnsForAnyArgs(_ =>
                NextStep() is { } fault
                    ? Task.FromException<(FpgaCounts, FpgaAlarms)>(fault)
                    : Task.FromResult((new FpgaCounts(10m, 2500, 2500, 0, 0), FpgaAlarms.None)));
            Client.ApplySettingsAsync(default!, default).ReturnsForAnyArgs(call =>
            {
                if (RestoreFault is not null)
                {
                    return Task.FromException(RestoreFault);
                }

                if (!IgnoreRestore)
                {
                    FpgaCounterSettings settings = call.Arg<FpgaCounterSettings>();
                    Board[settings.Reference.Channel] = settings.Reference;
                    Board[settings.UnderTest.Channel] = settings.UnderTest;
                }

                return Task.CompletedTask;
            });
            Client.ReadChannelAsync(default, default).ReturnsForAnyArgs(call => Task.FromResult(Board[call.Arg<int>()]));
        }

        public IFpgaCounterClient Client { get; } = Substitute.For<IFpgaCounterClient>();

        public FpgaCounterSettings Saved { get; } = FpgaCounterSettings.Default;

        public Dictionary<int, FpgaChannelSettings> Board { get; } = [];

        public Exception? RestoreFault { get; init; }

        public bool IgnoreRestore { get; init; }

        private static Task Fail(Exception? fault) => fault is null ? Task.CompletedTask : Task.FromException(fault);

        private Exception? NextStep()
        {
            int current = _step++;
            if (current != _failAtStep)
            {
                return null;
            }

            return _fault switch
            {
                "instrument" => new InstrumentException(InstrumentErrorKind.InstrumentRejected, "ERR 3 / ERR 4 simulado"),
                "cancel" => new OperationCanceledException(),
                "disposed" => new ObjectDisposedException("puerto"),
                "invalidop" => new InvalidOperationException("estado"),
                "unexpected" => new TimeoutException("inesperado"),
                _ => null,
            };
        }
    }
}
