namespace ElectronicaLab.Infrastructure.Instruments;

/// <summary>
/// Señales simuladas del patrón y del IBP, comunes a los simuladores del FCA3100 y del contador FPGA: con «Ambos» los dos
/// equipos «ven» las mismas frecuencias, como en el banco real (la señal se reparte a los dos). Solo modo simulación.
/// </summary>
public sealed class SimulatedFlowSignal
{
    private double _referenceHz = 250;
    private double _underTestHz = 252;

    /// <summary>Frecuencia del patrón [Hz] (FCA3100 canal A; FPGA BNC1). Por defecto 250 Hz, como el simulador del FCA3100.</summary>
    public double ReferenceHz
    {
        get => Volatile.Read(ref _referenceHz);
        set => Volatile.Write(ref _referenceHz, value);
    }

    /// <summary>Frecuencia del IBP [Hz] (FCA3100 canal B; FPGA BNC2). Por defecto 252 Hz.</summary>
    public double UnderTestHz
    {
        get => Volatile.Read(ref _underTestHz);
        set => Volatile.Write(ref _underTestHz, value);
    }
}
