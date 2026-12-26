using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Tests.Qa.Iteration7;

/// <summary>
/// QA7: «Probar filtro» en dos pasadas con fallos inyectados en cada paso de la SEGUNDA pasada (QA6 solo cubría la primera),
/// fallos del CLR de la restauración (ERR 3, tiempo agotado, puerto cerrado) y una placa que responde OK pero no aplica.
/// Cliente falso (NSubstitute): no se abre ningún puerto.
/// </summary>
public sealed class Qa7RestoreFaultTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    /// <summary>Pasos: 0..4 pasada del patrón (CH, CH, CLR, GATE, espera) y 5..9 pasada del IBP.</summary>
    public static TheoryData<int, string> SecondPassFaults()
    {
        var data = new TheoryData<int, string>();
        foreach (int step in new[] { 5, 6, 7, 8, 9 })
        {
            foreach (string kind in new[] { "err3", "err4", "timeout", "cancel", "disposed" })
            {
                data.Add(step, kind);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(SecondPassFaults))]
    public async Task RunAsync_FaultInSecondPass_KeepsFirstPassResult_AndRestoresWithoutUserToken(int step, string kind)
    {
        // Arrange
        var fake = new Board(failAtStep: step, fault: kind);
        var runner = new FpgaFilterTestRunner(fake.Client);
        using var cancellation = new CancellationTokenSource();

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, cancellation.Token);

        // Assert: la pasada del patrón queda medida, la del IBP no, y la placa vuelve a lo guardado (CH? lo confirma)
        Assert.Equal(kind == "cancel" ? FpgaFilterTestStatus.Cancelled : FpgaFilterTestStatus.Failed, result.Status);
        Assert.False(result.Passes);
        Assert.Equal(FpgaFilterInputOutcome.Passes, result.For(FpgaFilterTestInput.Reference)?.Outcome);
        Assert.Equal(FpgaFilterInputOutcome.NotMeasured, result.For(FpgaFilterTestInput.UnderTest)?.Outcome);
        await fake.Client.Received(1).ApplySettingsAsync(fake.Saved, CancellationToken.None);
        Assert.True(result.Restore.Verified, result.Describe());
        Assert.Equal(fake.Saved.Reference, fake.Channels[1]);
        Assert.Equal(fake.Saved.UnderTest, fake.Channels[2]);
        Assert.Contains("restaurado=si", result.AuditDetail(), StringComparison.Ordinal);
        if (step == 9)
        {
            // La compuerta de la segunda pasada estaba abierta: CLR (sin el token del usuario) antes de restaurar.
            await fake.Client.Received(1).ClearAsync(CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("err3")]
    [InlineData("timeout")]
    [InlineData("disposed")]
    public async Task Restore_ClrFails_StillSendsChannelsAndReportsHonestly(string kind)
    {
        // Arrange: fallo durante la espera de la pasada 1 (compuerta abierta) y el CLR de la restauración también falla
        var fake = new Board(failAtStep: 4, fault: "err4") { RestoreClearFault = Board.Fault(kind) };
        var runner = new FpgaFilterTestRunner(fake.Client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None);

        // Assert: los CH: se envían igual (guía §3.5) y se comprueban con CH?
        await fake.Client.Received(1).ApplySettingsAsync(fake.Saved, CancellationToken.None);
        Assert.True(result.Restore.Verified, result.Describe());
        Assert.Equal(fake.Saved.UnderTest, fake.Channels[2]);
    }

    [Fact]
    public async Task Restore_PortClosedAfterClrTimeout_IsNotVerified_AndTellsTheUserWhatToDo()
    {
        // Arrange: el CLR agota el tiempo y el cliente cierra el puerto: ApplySettings ya no puede enviar nada
        var fake = new Board(failAtStep: 4, fault: "err4")
        {
            RestoreClearFault = Board.Fault("timeout"),
            RestoreFault = new InstrumentException(InstrumentErrorKind.InvalidState, "El contador FPGA no está conectado."),
        };
        var runner = new FpgaFilterTestRunner(fake.Client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None);

        // Assert
        Assert.False(result.Restore.Verified);
        string text = result.Describe();
        Assert.Contains("ATENCIÓN", text, StringComparison.Ordinal);
        Assert.Contains("Restaurar configuración de la placa", text, StringComparison.Ordinal);
        Assert.Contains("restaurado=no", result.AuditDetail(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PrepareGate_BoardAcknowledgesButIgnoresChannelCommands_DoesNotMeasure()
    {
        // Arrange: la placa responde OK a CH: pero sigue con CH2 en la entrada del patrón (fallo de firmware o de cable).
        // FpgaPulseCounter reaplica al ver la diferencia con CH?, pero ¿lo vuelve a comprobar antes de medir?
        IFpgaCounterClient client = Substitute.For<IFpgaCounterClient>();
        FpgaCounterSettings saved = FpgaCounterSettings.Default;
        client.AppliedSettings.Returns(saved);
        client.Mode.Returns(FpgaMode.Auto);
        client.ReadStatusAsync(default).ReturnsForAnyArgs(new FpgaStatus(FpgaMeasurementState.Idle, FpgaMode.Auto, [1, 2], 0m, 0, FpgaAlarms.None));
        client.ReadChannelAsync(default, default).ReturnsForAnyArgs(call =>
            call.Arg<int>() == 1 ? saved.Reference : saved.UnderTest with { Source = saved.Reference.Source });
        var counter = new FpgaPulseCounter(client, TimeProvider.System);

        // Act
        Exception? failure = await Record.ExceptionAsync(() => counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None));

        // Assert: no debe quedar preparada una fila con CH2 midiendo el patrón
        Assert.IsType<InstrumentException>(failure);
    }

    /// <summary>Placa falsa: canales en memoria y un fallo inyectable en un paso de las dos pasadas.</summary>
    private sealed class Board
    {
        private readonly int _failAtStep;
        private readonly string _fault;
        private int _step;

        public Board(int failAtStep, string fault)
        {
            _failAtStep = failAtStep;
            _fault = fault;
            Channels[1] = Saved.Reference;
            Channels[2] = Saved.UnderTest;
            Client.State.Returns(InstrumentConnectionState.Connected);
            Client.AppliedSettings.Returns(Saved);
            Client.Mode.Returns(FpgaMode.Auto);
            Client.ReadStatusAsync(default).ReturnsForAnyArgs(new FpgaStatus(FpgaMeasurementState.Idle, FpgaMode.Auto, [1, 2], 0m, 0, FpgaAlarms.None));
            Client.ApplyChannelAsync(default!, default).ReturnsForAnyArgs(call =>
            {
                Exception? failure = NextStep();
                if (failure is null)
                {
                    FpgaChannelSettings channel = call.Arg<FpgaChannelSettings>();
                    Channels[channel.Channel] = channel;
                }

                return failure is null ? Task.CompletedTask : Task.FromException(failure);
            });
            Client.ClearAsync(default).ReturnsForAnyArgs(call =>
            {
                if (call.Arg<CancellationToken>() == CancellationToken.None && Restoring)
                {
                    return RestoreClearFault is null ? Task.CompletedTask : Task.FromException(RestoreClearFault);
                }

                return Fail(NextStep());
            });
            Client.StartGateAsync(default, default).ReturnsForAnyArgs(_ =>
                NextStep() is { } failure ? Task.FromException<(long, TimeSpan)>(failure) : Task.FromResult((0L, TimeSpan.Zero)));
            Client.WaitForGateEndAsync(default, default).ReturnsForAnyArgs(_ =>
            {
                Exception? failure = NextStep();
                if (failure is not null)
                {
                    Restoring = true;
                    return Task.FromException<(FpgaCounts, FpgaAlarms)>(failure);
                }

                return Task.FromResult((new FpgaCounts(10m, 2500, 2500, 0, 0), FpgaAlarms.None));
            });
            Client.ApplySettingsAsync(default!, default).ReturnsForAnyArgs(call =>
            {
                if (RestoreFault is not null)
                {
                    return Task.FromException(RestoreFault);
                }

                FpgaCounterSettings settings = call.Arg<FpgaCounterSettings>();
                Channels[settings.Reference.Channel] = settings.Reference;
                Channels[settings.UnderTest.Channel] = settings.UnderTest;
                return Task.CompletedTask;
            });
            Client.ReadChannelAsync(default, default).ReturnsForAnyArgs(call => Task.FromResult(Channels[call.Arg<int>()]));
        }

        public IFpgaCounterClient Client { get; } = Substitute.For<IFpgaCounterClient>();

        public FpgaCounterSettings Saved { get; } = FpgaCounterSettings.Default;

        public Dictionary<int, FpgaChannelSettings> Channels { get; } = [];

        public Exception? RestoreClearFault { get; init; }

        public Exception? RestoreFault { get; init; }

        private bool Restoring { get; set; }

        public static Exception? Fault(string kind) => kind switch
        {
            "err3" => new InstrumentException(InstrumentErrorKind.InvalidState, "El contador FPGA está en MANUAL (ERR 3)."),
            "err4" => new InstrumentException(InstrumentErrorKind.InstrumentRejected, "El contador FPGA ya está midiendo (ERR 4: ocupado)."),
            "timeout" => new InstrumentException(InstrumentErrorKind.Timeout, "El contador FPGA no respondió a tiempo."),
            "cancel" => new OperationCanceledException(),
            "disposed" => new ObjectDisposedException("puerto"),
            _ => null,
        };

        private static Task Fail(Exception? failure) => failure is null ? Task.CompletedTask : Task.FromException(failure);

        private Exception? NextStep()
        {
            int current = _step++;
            return current == _failAtStep ? Fault(_fault) : null;
        }
    }
}
