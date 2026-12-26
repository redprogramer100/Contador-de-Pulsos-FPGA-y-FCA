using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Configuración del contador FPGA con la que se midió (trazabilidad): fuente, flanco y filtro de ruido de cada canal y
/// factor ppm. Se guarda en el borrador (<see cref="CalibrationDocument.FpgaConfigurations"/>) y sale en los metadatos del
/// Excel y del CSV exportados.
/// </summary>
/// <param name="Reference">Canal del patrón.</param>
/// <param name="UnderTest">Canal del IBP.</param>
/// <param name="TimeBaseCorrectionPpm">Factor de corrección de la base de tiempo [ppm].</param>
public sealed record FpgaMeasurementTrace(FpgaChannelSettings Reference, FpgaChannelSettings UnderTest, double TimeBaseCorrectionPpm)
{
    /// <summary>Traza a partir de la configuración aplicada.</summary>
    /// <param name="settings">Configuración aplicada al contador.</param>
    /// <returns>Traza.</returns>
    public static FpgaMeasurementTrace From(FpgaCounterSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new FpgaMeasurementTrace(settings.Reference, settings.UnderTest, settings.TimeBaseCorrectionPpm);
    }

    /// <summary><c>true</c> si los valores están dentro de los rangos del firmware (para descartar un borrador manipulado).</summary>
    /// <returns><c>true</c> si es usable.</returns>
    public bool IsValid() =>
        IsValid(Reference) && IsValid(UnderTest)
        && double.IsFinite(TimeBaseCorrectionPpm) && Math.Abs(TimeBaseCorrectionPpm) <= FpgaCounterSettings.MaxCorrectionPpm;

    /// <summary>Misma configuración de hardware y ppm (el rótulo no cuenta).</summary>
    /// <param name="other">Otra traza.</param>
    /// <returns><c>true</c> si es igual.</returns>
    public bool SameAs(FpgaMeasurementTrace? other) =>
        other is not null && SameChannel(Reference, other.Reference) && SameChannel(UnderTest, other.UnderTest)
        && TimeBaseCorrectionPpm.Equals(other.TimeBaseCorrectionPpm);

    private static bool SameChannel(FpgaChannelSettings a, FpgaChannelSettings b) =>
        a.Channel == b.Channel && a.Source == b.Source && a.Edge == b.Edge && a.FilterCycles == b.FilterCycles;

    private static bool IsValid(FpgaChannelSettings? channel) =>
        channel is not null
        && channel.Channel is >= 1 and <= FpgaCounterSettingsValidator.ChannelCount
        && channel.Source is >= 0 and <= FpgaCounterSettingsValidator.MaxSource
        && channel.FilterCycles is >= 0 and <= FpgaCounterSettingsValidator.MaxFilterCycles
        && Enum.IsDefined(channel.Edge);
}
