using System.Reflection;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Tests.Instruments.Fpga;

namespace ElectronicaLab.Tests.Qa.Iteration7;

/// <summary>
/// QA7 (re-verificación de QA6-002): el selector pasa a MAN en CADA llamada de «Probar filtro» (dos pasadas y restauración),
/// con el cliente real sobre el simulador v1.3. Pase lo que pase: la placa queda como lo guardado (comprobado con CH?), el
/// cliente no queda con una compuerta «abierta» y, al volver a AUTO, la fila siguiente se prepara y mide con una compuerta
/// NUEVA (ningún !FIN de la compuerta de la prueba se cuela en la medición). Nunca se abre un puerto real.
/// </summary>
public sealed class Qa7ManualModeRestoreTests : IDisposable
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(10);

    private readonly FpgaTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    /// <summary>
    /// Llamadas del runner al cliente, en orden: 1 STAT?, pasada 1 (2 CH, 3 CH, 4 CLR, 5 GATE, 6 espera), pasada 2 (7 CH,
    /// 8 CH, 9 CLR, 10 GATE, 11 espera), restauración (12 ApplySettings, 13 CH? 1, 14 CH? 2). Se inyecta MAN justo antes de
    /// la llamada k o, en las esperas, mientras se espera el !FIN.
    /// </summary>
    public static TheoryData<int, bool> Injections()
    {
        var data = new TheoryData<int, bool>();
        for (int call = 2; call <= 14; call++)
        {
            data.Add(call, false);
        }

        data.Add(6, true);
        data.Add(11, true);
        return data;
    }

    [Theory]
    [MemberData(nameof(Injections))]
    public async Task RunAsync_ManualAtEachCall_RestoresVerified_AndNextRowMeasuresAFreshGate(int call, bool duringWait)
    {
        // Arrange
        await _rig.ConnectAsync();
        FpgaCounterSettings saved = _rig.Client.AppliedSettings!;
        IFpgaCounterClient client = ManualInjectingClient.Create(_rig, call, duringWait, Duration);
        var runner = new FpgaFilterTestRunner(client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

        // Assert: placa restaurada y comprobada, sin compuerta «abierta» en el cliente y cliente conectado
        Assert.True(result.Restore.Verified, $"llamada {call}: {result.Describe()}");
        Assert.Equal(saved.Reference.Source, _rig.Transport.SourceOf(1));
        Assert.Equal(saved.UnderTest.Source, _rig.Transport.SourceOf(2));
        Assert.Equal(saved.Reference.FilterCycles, _rig.Transport.FilterOf(1));
        Assert.Equal(saved.UnderTest.FilterCycles, _rig.Transport.FilterOf(2));
        Assert.False(_rig.Client.IsGateOpen);
        Assert.Equal(InstrumentConnectionState.Connected, _rig.Client.State);
        if (call <= 11)
        {
            Assert.NotEqual(FpgaFilterTestStatus.Completed, result.Status);
            Assert.False(result.Passes);
        }

        // Act: vuelta a AUTO y fila nueva de 1 s mientras el firmware quizá sigue contando la compuerta de la prueba
        _rig.Transport.SetMode(FpgaMode.Auto);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Client.Mode == FpgaMode.Auto, "llega !MODO AUTO");
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock);
        await counter.PrepareGateAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
        await _rig.Client.StartGateAsync(1000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = _rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(4));
        _rig.Clock.Advance(TimeSpan.FromSeconds(1));
        (FpgaCounts final, _) = await wait.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert: el !FIN es el de la compuerta nueva (1 s), no el de la prueba (10 s)
        Assert.Equal(1m, final.ElapsedSeconds);
        Assert.Equal(saved.UnderTest.Source, _rig.Transport.SourceOf(2));
    }

    [Fact]
    public async Task RunAsync_ManualJustBeforeWaitingForFin_VerdictMentionsManual()
    {
        // Arrange: el !MODO MAN llega entre el OK del GATE y la espera del !FIN (ventana corta pero posible)
        await _rig.ConnectAsync();
        IFpgaCounterClient client = ManualInjectingClient.Create(_rig, 6, duringWait: false, Duration);
        var runner = new FpgaFilterTestRunner(client);

        // Act
        FpgaFilterTestResult result = await runner.RunAsync(Duration, null, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(15));

        // Assert: el usuario debe leer por qué falló (selector en MANUAL), no «no hay ninguna compuerta abierta»
        Assert.Equal(FpgaFilterTestStatus.Failed, result.Status);
        Assert.Contains("MANUAL", result.Verdict, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilterTestAfterManualDuringACalibrationRow_FirmwareStillCounting_IsRefusedWithoutTouchingTheBoard()
    {
        // Arrange: una fila de calibración se invalida por MAN; el firmware sigue contando su compuerta (EST=CONT)
        await _rig.ConnectAsync();
        var counter = new FpgaPulseCounter(_rig.Client, _rig.Clock);
        await counter.PrepareGateAsync(TimeSpan.FromSeconds(100), CancellationToken.None);
        await _rig.Client.StartGateAsync(100_000);
        Task wait = _rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(103));
        _rig.Transport.SetMode(FpgaMode.Manual);
        await Assert.ThrowsAsync<InstrumentException>(() => wait.WaitAsync(TimeSpan.FromSeconds(5)));
        _rig.Transport.SetMode(FpgaMode.Auto);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Client.Mode == FpgaMode.Auto, "llega !MODO AUTO");
        int before = _rig.Transport.Received.Count;

        // Act
        FpgaFilterTestResult result = await new FpgaFilterTestRunner(_rig.Client).RunAsync(Duration, null, CancellationToken.None);

        // Assert: no se ejecuta ni se toca nada (ni CH:, ni CLR, ni GATE) y no dice «ATENCIÓN»
        Assert.False(result.Restore.Attempted);
        Assert.DoesNotContain("ATENCIÓN", result.Describe(), StringComparison.Ordinal);
        Assert.Equal(["STAT?"], _rig.Transport.Received.Skip(before));
    }

    /// <summary>
    /// Envoltorio del cliente real que cuenta las llamadas a métodos asíncronos y pone el selector del simulador en MAN
    /// antes de la llamada indicada (o durante la espera del !FIN). Si no se inyecta en una espera, adelanta el reloj para
    /// que la compuerta termine.
    /// </summary>
    public class ManualInjectingClient : DispatchProxy
    {
        private FpgaTestRig _rig = null!;
        private int _injectAt;
        private bool _duringWait;
        private TimeSpan _gate;
        private int _calls;

        internal static IFpgaCounterClient Create(FpgaTestRig rig, int injectAt, bool duringWait, TimeSpan gate)
        {
            IFpgaCounterClient proxy = Create<IFpgaCounterClient, ManualInjectingClient>();
            var self = (ManualInjectingClient)(object)proxy;
            self._rig = rig;
            self._injectAt = injectAt;
            self._duringWait = duringWait;
            self._gate = gate;
            return proxy;
        }

        /// <inheritdoc />
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            bool isCall = typeof(Task).IsAssignableFrom(targetMethod.ReturnType);
            if (!isCall)
            {
                return Forward(targetMethod, args);
            }

            int call = Interlocked.Increment(ref _calls);
            bool isWait = targetMethod.Name == nameof(IFpgaCounterClient.WaitForGateEndAsync);
            if (call == _injectAt && !(_duringWait && isWait))
            {
                SetManual();
            }

            object? task = Forward(targetMethod, args);
            if (isWait)
            {
                if (call == _injectAt && _duringWait)
                {
                    SetManual();
                }
                else
                {
                    _rig.Clock.Advance(_gate);
                }
            }

            return task;
        }

        private object? Forward(MethodInfo method, object?[]? args)
        {
            try
            {
                return method.Invoke(_rig.Client, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }
        }

        private void SetManual()
        {
            _rig.Transport.SetMode(FpgaMode.Manual);
            DateTime limit = DateTime.UtcNow.AddSeconds(5);
            while (_rig.Client.Mode != FpgaMode.Manual && DateTime.UtcNow < limit)
            {
                Thread.Sleep(5);
            }
        }
    }
}
