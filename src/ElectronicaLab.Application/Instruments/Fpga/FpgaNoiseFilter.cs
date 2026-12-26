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

    private const int ThousandsGroupSize = 3;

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

    /// <summary>
    /// Ciclos más cercanos a una duración [ns], limitados a 0..255. Igual que <c>NDesdeNs</c> de la guía del firmware §3.5
    /// (<c>Math.Round</c> por defecto, redondeo al par): 205 ns → 20, 215 ns → 22, 5 ns → 0, 25 ns → 2.
    /// </summary>
    /// <param name="nanoseconds">Duración [ns].</param>
    /// <returns>Ciclos.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si no es un número finito.</exception>
    public static int CyclesFromNanoseconds(double nanoseconds)
    {
        if (!double.IsFinite(nanoseconds))
        {
            throw new ArgumentOutOfRangeException(nameof(nanoseconds), nanoseconds, "La duración del filtro debe ser un número.");
        }

        return Math.Clamp((int)Math.Round(nanoseconds / CycleNanoseconds, MidpointRounding.ToEven), 0, MaxCycles);
    }

    /// <summary>
    /// Lee la duración del filtro escrita por el usuario [ns], comprueba que esté entre 0 y 2550 ns y la redondea al múltiplo
    /// de 10 ns más cercano (al par, como la guía). Admite el sufijo «ns», números enteros con o sin el separador de miles de
    /// la cultura actual («1000», «1.000» en es-BO, «1,000» en en-US) y decimales con una o dos cifras («204,9»). Rechaza lo
    /// ambiguo: tres cifras tras un separador que no es el de miles («1,000» en es-BO podría ser 1 o 1000 ns) y los decimales
    /// por debajo de 10 ns, que apagarían el filtro sin que el usuario lo quisiera.
    /// </summary>
    /// <param name="text">Texto («200», «200 ns», «1.000», «205,4»).</param>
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

        NumberParse parsed = ParseNumber(trimmed, CultureInfo.CurrentCulture);
        if (parsed.Kind == NumberKind.Ambiguous)
        {
            error = string.Create(CultureInfo.CurrentCulture, $"«{trimmed}» es ambiguo: escribe el filtro en nanosegundos enteros, sin separadores (por ejemplo 1000 para 1 µs o {MaxNanoseconds} para el máximo).");
            return false;
        }

        if (parsed.Kind == NumberKind.Invalid)
        {
            error = "Escribe el filtro de ruido en nanosegundos enteros (por ejemplo 200).";
            return false;
        }

        double nanoseconds = parsed.Value;
        if (nanoseconds is < 0 or > MaxNanoseconds)
        {
            // Sin separador de miles: «2.550» se confundiría con 2,55 en otras culturas (QA6-003).
            error = string.Create(CultureInfo.InvariantCulture, $"El filtro de ruido debe estar entre 0 y {MaxNanoseconds} ns.");
            return false;
        }

        if (parsed.Kind == NumberKind.Decimal && nanoseconds > 0 && nanoseconds < CycleNanoseconds)
        {
            error = string.Create(CultureInfo.InvariantCulture, $"El filtro de ruido va en pasos de {CycleNanoseconds} ns: escribe 0 para apagarlo o un número entero de nanosegundos (por ejemplo 200).");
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

    /// <summary>
    /// Interpreta el número escrito: entero (con o sin separador de miles de la cultura), decimal con 1 o 2 cifras tras la
    /// coma o el punto, o ambiguo (3 cifras tras un separador que no es el de miles de la cultura).
    /// </summary>
    private static NumberParse ParseNumber(string text, CultureInfo culture)
    {
        if (text.Length == 0)
        {
            return NumberParse.Invalid;
        }

        bool negative = text.StartsWith('-');
        string digits = negative ? text[1..] : text;
        string group = culture.NumberFormat.NumberGroupSeparator;
        if (IsAllDigits(digits))
        {
            return Integer(digits, negative);
        }

        // «1.000» o «2.550» con el separador de miles de la cultura (es-BO: punto): son enteros (QA6-003).
        if (group.Length == 1 && IsGroupedInteger(digits, group[0]))
        {
            return Integer(digits.Replace(group, string.Empty, StringComparison.Ordinal), negative);
        }

        int separator = digits.IndexOfAny([',', '.']);
        if (separator <= 0 || separator != digits.LastIndexOfAny([',', '.']))
        {
            return NumberParse.Invalid;
        }

        string whole = digits[..separator];
        string fraction = digits[(separator + 1)..];
        if (!IsAllDigits(whole) || !IsAllDigits(fraction))
        {
            return NumberParse.Invalid;
        }

        // Tres cifras tras un separador que no es el de miles: puede ser un millar o un decimal; no se adivina.
        if (fraction.Length == ThousandsGroupSize)
        {
            return NumberParse.Ambiguous;
        }

        return double.TryParse(whole + "." + fraction, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
            ? new NumberParse(NumberKind.Decimal, negative ? -value : value)
            : NumberParse.Invalid;
    }

    private static NumberParse Integer(string digits, bool negative) =>
        double.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out double value)
            ? new NumberParse(NumberKind.Integer, negative ? -value : value)
            : NumberParse.Invalid;

    private static bool IsAllDigits(string text) => text.Length > 0 && text.All(char.IsAsciiDigit);

    // «1.000», «12.345.678»: 1 a 3 cifras y después grupos de exactamente 3.
    private static bool IsGroupedInteger(string text, char group)
    {
        string[] parts = text.Split(group);
        return parts.Length > 1
            && parts[0].Length is >= 1 and <= ThousandsGroupSize && IsAllDigits(parts[0])
            && parts.Skip(1).All(part => part.Length == ThousandsGroupSize && IsAllDigits(part));
    }

    private static void EnsureCycles(int cycles)
    {
        if (cycles is < 0 or > MaxCycles)
        {
            throw new ArgumentOutOfRangeException(nameof(cycles), cycles, "El filtro debe estar entre 0 y 255 ciclos de 10 ns.");
        }
    }

    private enum NumberKind
    {
        Invalid,
        Integer,
        Decimal,
        Ambiguous,
    }

    private readonly record struct NumberParse(NumberKind Kind, double Value)
    {
        public static NumberParse Invalid => new(NumberKind.Invalid, 0);

        public static NumberParse Ambiguous => new(NumberKind.Ambiguous, 0);
    }
}
