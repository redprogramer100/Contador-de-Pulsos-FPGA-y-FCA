namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>
/// Último aviso de límite del filtro de ruido del contador FPGA, compartido entre el panel «Conexión contador FPGA» y la
/// página de adquisición (singleton). Quien mide la frecuencia (<c>FREQ?</c>) informa aquí; quien muestra el aviso se
/// suscribe a <see cref="Changed"/>. Solo avisa: nunca bloquea la medición.
/// </summary>
public sealed class FpgaFilterLimitMonitor
{
    private readonly object _sync = new();
    private string? _warningText;

    /// <summary>El aviso cambió (puede llegar desde un hilo de fondo).</summary>
    public event EventHandler? Changed;

    /// <summary>Aviso para el usuario, o <c>null</c> si las señales están lejos del límite del filtro (o no hay medida).</summary>
    public string? WarningText
    {
        get
        {
            lock (_sync)
            {
                return _warningText;
            }
        }
    }

    /// <summary><c>true</c> si hay aviso.</summary>
    public bool HasWarning => WarningText is not null;

    /// <summary>Evalúa las frecuencias medidas con el filtro de cada canal y actualiza el aviso.</summary>
    /// <param name="settings">Configuración aplicada (filtro de cada canal).</param>
    /// <param name="referenceHz">Frecuencia del canal del patrón [Hz], o <c>null</c> si no hay medida.</param>
    /// <param name="underTestHz">Frecuencia del canal del IBP [Hz], o <c>null</c> si no hay medida.</param>
    /// <returns>El aviso nuevo, o <c>null</c>.</returns>
    public string? Report(FpgaCounterSettings settings, double? referenceHz, double? underTestHz)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string? warning = FpgaBoardDescriptions.DescribeFilterLimits(settings, referenceHz, underTestHz);
        Set(warning);
        return warning;
    }

    /// <summary>Quita el aviso (al desconectar).</summary>
    public void Clear() => Set(null);

    private void Set(string? warning)
    {
        lock (_sync)
        {
            if (string.Equals(_warningText, warning, StringComparison.Ordinal))
            {
                return;
            }

            _warningText = warning;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }
}
