using System.Globalization;

namespace ElectronicaLab.Application.Instruments.Fpga;

/// <summary>Opción de la lista «Filtro de ruido» de un canal.</summary>
/// <param name="Label">Texto para el usuario («200 ns (recomendado)»).</param>
/// <param name="Cycles">Ciclos de 10 ns de <c>CH:FILT</c>, o <c>null</c> para «Personalizado» (el usuario escribe los ns).</param>
public sealed record FpgaFilterPreset(string Label, int? Cycles)
{
    /// <summary><c>true</c> si es la opción «Personalizado».</summary>
    public bool IsCustom => Cycles is null;

    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// Conversiones del filtro de ruido del contador FPGA (<c>CH:FILT n 0..255</c>, guía del firmware v1.3 §3.5): un cambio de
/// nivel solo se acepta si dura <c>n</c> ciclos seguidos de 10 ns. Funciones puras, sin estado.
/// </summary>
public static class FpgaNoiseFilter
{
    /// <summary>Duración de un ciclo del reloj de muestreo [ns] (100 MHz).</summary>
    public const int CycleNanoseconds = 10;

    /// <summary>Ciclos máximos de <c>CH:FILT</c>.</summary>
    public const int MaxCycles = FpgaCounterSettingsValidator.MaxFilterCycles;

    /// <summary>Filtro máximo [ns] (255 ciclos).</summary>
    public const int MaxNanoseconds = MaxCycles * CycleNanoseconds;

    /// <summary>Valor recomendado por la guía para los BNC con ruido: 20 ciclos = 200 ns (deja pasar hasta ~2,5 MHz).</summary>
    public const int RecommendedCycles = 20;

    /// <summary>Frecuencia máxima sin filtro [Hz]: el límite del muestreo a 100 MHz con ciclo de trabajo del 50 %.</summary>
    public const double UnfilteredMaxFrequencyHz = 50e6;

    /// <summary>
    /// Fracción de la frecuencia máxima del filtro a partir de la cual se avisa: por encima del 50 % el pulso más angosto se
    /// acerca a la duración del filtro (con un ciclo de trabajo distinto del 50 % se perderían pulsos).
    /// </summary>
    public const double LimitWarningFraction = 0.5;

    private const double SecondsPerNanosecond = 1e-9;

    /// <summary>Opciones de la lista: Apagado, 100 ns, 200 ns (recomendado), 1 µs y Personalizado.</summary>
    public static IReadOnlyList<FpgaFilterPreset> Presets { get; } =
    [
        new("Apagado", 0),
        new("100 ns", 10),
        new("200 ns (recomendado)", RecommendedCycles),
        new("1 µs", 100),
        new("Personalizado", null),
    ];

    /// <summary>Duración del filtro [ns] (guía: <c>FiltroNs</c>; 20 → 200 ns).</summary>
    /// <param name="cycles">Ciclos de 10 ns (0..255).</param>
    /// <returns>Nanosegundos.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="cycles"/> está fuera de 0..255.</exception>
    public static int ToNanoseconds(int cycles)
    {
        EnsureCycles(cycles);
        return cycles * CycleNanoseconds;
    }

    /// <summary>
    /// Frecuencia máxima que deja pasar el filtro con un ciclo de trabajo del 50 % [Hz] (guía: <c>FrecMaxHz</c>):
    /// 1 / (2·n·10 ns); sin filtro, ~50 MHz.
    /// </summary>
    /// <param name="cycles">Ciclos de 10 ns (0..255).</param>
    /// <returns>Hz (20 → 2,5 MHz).</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si <paramref name="cycles"/> está fuera de 0..255.</exception>
    public static double MaxFrequencyHz(int cycles)
    {
        EnsureCycles(cycles);
        return cycles == 0 ? UnfilteredMaxFrequencyHz : 1.0 / (2.0 * cycles * CycleNanoseconds * SecondsPerNanosecond);
    }

    /// <summary>Ciclos más cercanos a una duración [ns], limitados a 0..255 (guía: <c>NDesdeNs</c>; 205 ns → 20 o 21).</summary>
    /// <param name="nanoseconds">Duración [ns].</param>
    /// <returns>Ciclos.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si no es un número finito.</exception>
    public static int CyclesFromNanoseconds(double nanoseconds)
    {
        if (!double.IsFinite(nanoseconds))
        {
            throw new ArgumentOutOfRangeException(nameof(nanoseconds), nanoseconds, "La duración del filtro debe ser un número.");
        }

        return Math.Clamp((int)Math.Round(nanoseconds / CycleNanoseconds, MidpointRounding.AwayFromZero), 0, MaxCycles);
    }

    /// <summary>
    /// Lee la duración del filtro escrita por el usuario [ns] (coma o punto; admite el sufijo «ns»), comprueba que esté entre
    /// 0 y 2550 ns y la redondea al múltiplo de 10 ns más cercano.
    /// </summary>
    /// <param name="text">Texto («200», «200 ns», «205,4»).</param>
    /// <param name="cycles">Ciclos de 10 ns si es válido.</param>
    /// <param name="error">Mensaje para el usuario si no es válido; <c>null</c> si lo es.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool TryParseNanoseconds(string? text, out int cycles, out string? error)
    {
        cycles = 0;
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.EndsWith("ns", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^2].TrimEnd();
        }

        if (trimmed.Length == 0 || !TryParseNumber(trimmed, out double nanoseconds))
        {
            error = "Escribe el filtro de ruido en nanosegundos (por ejemplo 200).";
            return false;
        }

        if (nanoseconds is < 0 or > MaxNanoseconds)
        {
            error = string.Create(CultureInfo.CurrentCulture, $"El filtro de ruido debe estar entre 0 y {MaxNanoseconds:N0} ns.");
            return false;
        }

        cycles = CyclesFromNanoseconds(nanoseconds);
        error = null;
        return true;
    }

    /// <summary>Duración del filtro para mostrar («Apagado», «200 ns», «1 µs», «2,55 µs»).</summary>
    /// <param name="cycles">Ciclos de 10 ns (0..255).</param>
    /// <returns>Texto.</returns>
    public static string DescribeDuration(int cycles)
    {
        int nanoseconds = ToNanoseconds(cycles);
        return nanoseconds switch
        {
            0 => "Apagado",
            < 1000 => string.Create(CultureInfo.CurrentCulture, $"{nanoseconds} ns"),
            _ => string.Create(CultureInfo.CurrentCulture, $"{nanoseconds / 1000.0:0.##} µs"),
        };
    }

    /// <summary>Frecuencia máxima del filtro para mostrar junto al control («máx. ≈ 2,5 MHz», «máx. ≈ 196 kHz»).</summary>
    /// <param name="cycles">Ciclos de 10 ns (0..255).</param>
    /// <returns>Texto.</returns>
    public static string DescribeMaxFrequency(int cycles) => "máx. ≈ " + FormatFrequency(MaxFrequencyHz(cycles));

    /// <summary>Frecuencia legible con 3 cifras significativas como mucho («2,5 MHz», «196 kHz», «850 Hz»).</summary>
    /// <param name="hz">Frecuencia [Hz].</param>
    /// <returns>Texto.</returns>
    public static string FormatFrequency(double hz)
    {
        (double value, string unit) = Math.Abs(hz) switch
        {
            >= 1e6 => (hz / 1e6, "MHz"),
            >= 1e3 => (hz / 1e3, "kHz"),
            _ => (hz, "Hz"),
        };
        string format = Math.Abs(value) >= 100 ? "0" : Math.Abs(value) >= 10 ? "0.#" : "0.##";
        return value.ToString(format, CultureInfo.CurrentCulture) + " " + unit;
    }

    /// <summary>
    /// <c>true</c> si la frecuencia medida supera el 50 % de la frecuencia máxima del filtro (<see cref="LimitWarningFraction"/>):
    /// conviene avisar, porque con pulsos más angostos que el filtro se pierden cuentas.
    /// </summary>
    /// <param name="measuredHz">Frecuencia medida [Hz], o <c>null</c> si no hay medida.</param>
    /// <param name="cycles">Ciclos del filtro.</param>
    /// <returns><c>true</c> si hay que avisar.</returns>
    public static bool IsNearLimit(double? measuredHz, int cycles) =>
        measuredHz is { } hz && double.IsFinite(hz) && hz > LimitWarningFraction * MaxFrequencyHz(cycles);

    private static bool TryParseNumber(string text, out double value) =>
        double.TryParse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static void EnsureCycles(int cycles)
    {
        if (cycles is < 0 or > MaxCycles)
        {
            throw new ArgumentOutOfRangeException(nameof(cycles), cycles, "El filtro debe estar entre 0 y 255 ciclos de 10 ns.");
        }
    }
}
