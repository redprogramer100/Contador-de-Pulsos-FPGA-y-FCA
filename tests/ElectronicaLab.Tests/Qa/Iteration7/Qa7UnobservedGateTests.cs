using System.Runtime.CompilerServices;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Tests.Instruments.Fpga;

namespace ElectronicaLab.Tests.Qa.Iteration7;

/// <summary>
/// QA7-005: una espera del <c>!FIN</c> que falla por MANUAL y que nadie llega a esperar (p. ej. un <c>GATE</c> rechazado
/// con <c>ERR 3</c> justo después de crearla) no debe acabar en <see cref="TaskScheduler.UnobservedTaskException"/>.
/// Con el cliente real sobre el simulador; nunca se abre un puerto real.
/// </summary>
public sealed class Qa7UnobservedGateTests : IDisposable
{
    private readonly FpgaTestRig _rig = new();

    public void Dispose() => _rig.Dispose();

    [Fact]
    public async Task GateForgottenByManual_NobodyWaits_DoesNotRaiseUnobservedTaskException()
    {
        // Arrange
        var unobserved = new List<Exception>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            lock (unobserved)
            {
                // El evento es global: solo cuenta la excepción de esta espera.
                if (e.Exception.InnerExceptions.Any(inner => inner.Message == FpgaCounterClient.ManualDuringGateMessage))
                {
                    unobserved.Add(e.Exception);
                }
            }
        }

        await _rig.ConnectAsync();
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            // Act: compuerta abierta, el selector pasa a MAN y nadie espera el !FIN
            await OpenGateAndSwitchToManualAsync();
            for (int round = 0; round < 3; round++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
        }

        // Assert
        Assert.Empty(unobserved);
        Assert.Equal(FpgaMode.Manual, _rig.Client.Mode);
    }

    [Fact]
    public async Task WaitForGateEnd_AfterManualForgotTheGate_SaysManual()
    {
        // Arrange: el !MODO MAN llega entre el OK del GATE y la espera del !FIN
        await _rig.ConnectAsync();
        await OpenGateAndSwitchToManualAsync();

        // Act
        InstrumentException failure = await Assert.ThrowsAsync<InstrumentException>(() => _rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(5)));

        // Assert
        Assert.Equal(FpgaCounterClient.ManualDuringGateMessage, failure.Message);
    }

    // Sin inline: la espera del !FIN no debe quedar referenciada desde el marco de la prueba al llamar al recolector.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task OpenGateAndSwitchToManualAsync()
    {
        await _rig.Client.StartGateAsync(100_000);
        _rig.Transport.SetMode(FpgaMode.Manual);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Client.Mode == FpgaMode.Manual, "llega !MODO MAN");
    }
}
