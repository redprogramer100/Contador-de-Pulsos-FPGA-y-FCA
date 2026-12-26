using System.Globalization;

namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>
/// Textos para el usuario sobre la placa del contador FPGA (guía del firmware v1.3 §3.4): nombre de cada fuente física,
/// flanco, resumen de la configuración leída con <c>CH?</c> y aviso de límite del filtro de ruido. Funciones puras.
/// </summary>
public static class FpgaBoardDescriptions
{
    /// <summary>Fuente por defecto del CH1 en el firmware v1.3 (al encender, con <c>*RST</c> y en manual): BNC1 a 5 V.</summary>
    public const int FirmwareDefaultChannel1Source = 1;

    /// <summary>Fuente por defecto del CH2 en el firmware v1.3: BNC2 a 5 V.</summary>
    public const int FirmwareDefaultChannel2Source = 3;

    private static readonly string[] ConnectorSignals = ["S++", "S−−", "S_DIF", "S_DIF_REG"];

    /// <summary>Nombre legible de una fuente física de <c>CH:SRC</c> («BNC1 5 V», «RJ3 S_DIF»).</summary>
    /// <param name="source">Fuente (0..11).</param>
    /// <returns>Texto; «fuente n» si no es una fuente conocida.</returns>
    public static string DescribeSource(int source) => source switch
    {
        0 => "BNC1 3,3 V",
        1 => "BNC1 5 V",
        2 => "BNC2 3,3 V",
        3 => "BNC2 5 V",
        >= 4 and <= 7 => "RJ3 " + ConnectorSignals[source - 4],
        >= 8 and <= 11 => "RJ4 " + ConnectorSignals[source - 8],
        _ => string.Create(CultureInfo.InvariantCulture, $"fuente {source}"),
    };

    /// <summary>Flanco en palabras («flanco subida»).</summary>
    /// <param name="edge">Flanco.</param>
    /// <returns>Texto.</returns>
    public static string DescribeEdge(FpgaEdge edge) => edge switch
    {
        FpgaEdge.Rising => "flanco subida",
        FpgaEdge.Falling => "flanco bajada",
        FpgaEdge.Both => "ambos flancos",
        _ => "canal apagado",
    };

    /// <summary>Un canal tal como lo tiene la placa («CH1 BNC1 5 V · flanco subida · filtro 200 ns»).</summary>
    /// <param name="channel">Configuración leída con <c>CH?</c>.</param>
    /// <returns>Texto.</returns>
    public static string DescribeChannel(FpgaChannelSettings channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        string filter = channel.FilterCycles is >= 0 and <= FpgaNoiseFilter.MaxCycles
            ? channel.FilterCycles == 0 ? "sin filtro" : "filtro " + FpgaNoiseFilter.DescribeDuration(channel.FilterCycles)
            : string.Create(CultureInfo.InvariantCulture, $"filtro {channel.FilterCycles} ciclos");
        return string.Create(CultureInfo.InvariantCulture, $"CH{channel.Channel} {DescribeSource(channel.Source)} · {DescribeEdge(channel.Edge)} · {filter}");
    }

    /// <summary>Entrada de un canal para los metadatos («C1 · fuente 1 (BNC1 5 V) · flanco subida»).</summary>
    /// <param name="channel">Configuración del canal.</param>
    /// <returns>Texto.</returns>
    public static string DescribeInput(FpgaChannelSettings channel)
    {
        ArgumentNullException.ThrowIfNull(channel);
        return string.Create(CultureInfo.InvariantCulture, $"C{channel.Channel} · fuente {channel.Source} ({DescribeSource(channel.Source)}) · {DescribeEdge(channel.Edge)}");
    }

    /// <summary>
    /// Resumen de la placa para el panel: «Firmware 1.0 · CH1 BNC1 5 V · flanco subida · filtro 200 ns | CH2 …».
    /// </summary>
    /// <param name="firmware">Versión de firmware de <c>*IDN?</c>, o <c>null</c>.</param>
    /// <param name="channels">Canales leídos con <c>CH?</c>.</param>
    /// <returns>Texto.</returns>
    public static string DescribeBoard(string? firmware, IEnumerable<FpgaChannelSettings> channels)
    {
        ArgumentNullException.ThrowIfNull(channels);
        string text = string.Join(" | ", channels.Select(DescribeChannel));
        return string.IsNullOrWhiteSpace(firmware) ? text : $"Firmware {firmware.Trim()} · {text}";
    }

    /// <summary>
    /// Aviso de límite del filtro para un canal, o <c>null</c> si la frecuencia medida no supera el 50 % de la frecuencia
    /// máxima que deja pasar su filtro.
    /// </summary>
    /// <param name="role">Rótulo del canal («Patrón», «IBP»).</param>
    /// <param name="channel">Configuración del canal (filtro).</param>
    /// <param name="measuredHz">Frecuencia medida con <c>FREQ?</c> [Hz], o <c>null</c>.</param>
    /// <returns>Texto o <c>null</c>.</returns>
    public static string? DescribeFilterLimit(string role, FpgaChannelSettings channel, double? measuredHz)
    {
        ArgumentNullException.ThrowIfNull(channel);
        if (channel.FilterCycles is < 0 or > FpgaNoiseFilter.MaxCycles || !FpgaNoiseFilter.IsNearLimit(measuredHz, channel.FilterCycles))
        {
            return null;
        }

        return string.Create(
            CultureInfo.CurrentCulture,
            $"{role} (C{channel.Channel}): la señal mide {FpgaNoiseFilter.FormatFrequency(measuredHz!.Value)} y el filtro de {FpgaNoiseFilter.DescribeDuration(channel.FilterCycles)} deja pasar hasta ≈ {FpgaNoiseFilter.FormatFrequency(FpgaNoiseFilter.MaxFrequencyHz(channel.FilterCycles))}. Se pueden perder pulsos: baja el filtro de ruido de ese canal.");
    }

    /// <summary>Aviso conjunto de los dos canales, o <c>null</c> si ninguno está cerca del límite.</summary>
    /// <param name="settings">Configuración aplicada.</param>
    /// <param name="referenceHz">Frecuencia del canal del patrón [Hz], o <c>null</c>.</param>
    /// <param name="underTestHz">Frecuencia del canal del IBP [Hz], o <c>null</c>.</param>
    /// <returns>Texto o <c>null</c>.</returns>
    public static string? DescribeFilterLimits(FpgaCounterSettings settings, double? referenceHz, double? underTestHz)
    {
        ArgumentNullException.ThrowIfNull(settings);
        string?[] parts =
        [
            DescribeFilterLimit(settings.Reference.Role, settings.Reference, referenceHz),
            DescribeFilterLimit(settings.UnderTest.Role, settings.UnderTest, underTestHz),
        ];
        List<string> warnings = parts.OfType<string>().ToList();
        return warnings.Count == 0 ? null : string.Join(Environment.NewLine, warnings);
    }
}
