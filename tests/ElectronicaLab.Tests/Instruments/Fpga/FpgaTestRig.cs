using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Infrastructure.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>
/// Cliente del contador FPGA contra su simulador (nunca un puerto real). El reloj de la medición es manual: el tiempo solo
/// avanza con <see cref="ManualTimeProvider.Advance"/>, así el <c>!FIN</c> llega cuando la prueba lo decide. Los tiempos de
/// espera de comunicación son del reloj real (cortos).
/// </summary>
internal sealed class FpgaTestRig : IDisposable
{
    public FpgaTestRig(double frequencyErrorPpm = 0, bool autoAdvance = false, int connectAttempts = 1, int timeoutMilliseconds = 1000)
    {
        Clock = new ManualTimeProvider { AutoAdvanceTimers = autoAdvance };
        Signal = new SimulatedFlowSignal();
        Factory = new SimulatedFpgaTransportFactory(Clock, Signal) { FrequencyErrorPpm = frequencyErrorPpm };
        Client = new FpgaCounterClient(
            Factory,
            Options.Create(new FpgaOptions { TimeoutMilliseconds = timeoutMilliseconds, ConnectAttempts = connectAttempts, GateEndMarginMilliseconds = 3000 }),
            Clock,
            Audit,
            Substitute.For<ISessionService>(),
            NullLogger<FpgaCounterClient>.Instance);
    }

    public ManualTimeProvider Clock { get; }

    public SimulatedFlowSignal Signal { get; }

    public SimulatedFpgaTransportFactory Factory { get; }

    public IAuditLog Audit { get; } = Substitute.For<IAuditLog>();

    public FpgaCounterClient Client { get; }

    public SimulatedFpgaTransport Transport => Factory.LastOpened!;

    public static async Task WaitUntilAsync(Func<bool> condition, string because)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > limit)
            {
                Assert.Fail("No se cumplió a tiempo: " + because);
            }

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Avanza el reloj manual de <paramref name="step"/> en <paramref name="step"/> hasta que la tarea termine. La espera del
    /// <c>!FIN</c> crea su temporizador después del OK del <c>GATE</c>: con un único <c>Advance</c> justo tras ver el
    /// <c>GATE</c>, bajo carga el avance podía llegar antes que el temporizador y la prueba se quedaba esperando.
    /// </summary>
    public async Task<T> AdvanceUntilDoneAsync<T>(Task<T> task, TimeSpan step)
    {
        DateTime limit = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted)
        {
            if (DateTime.UtcNow > limit)
            {
                Assert.Fail("La tarea no terminó a tiempo aunque se avanzó el reloj.");
            }

            Clock.Advance(step);
            await Task.WhenAny(task, Task.Delay(20));
        }

        return await task;
    }

    public Task ConnectAsync(FpgaCounterSettings? settings = null) =>
        Client.ConnectAsync(SimulatedFpgaTransportFactory.SimulatedPortName, settings ?? FpgaCounterSettings.Default);

    public void Dispose() => Client.Dispose();
}
