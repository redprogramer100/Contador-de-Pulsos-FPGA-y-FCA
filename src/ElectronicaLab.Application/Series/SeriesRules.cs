using System.Globalization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Interpreta números escritos por el usuario: acepta coma o punto como separador decimal y rechaza separadores de miles,
/// exponentes y letras (misma regla que los factores K, QA-002). Nunca lanza.
/// </summary>
public static class DecimalText
{
    /// <summary>Intenta interpretar el texto.</summary>
    /// <param name="text">Texto escrito.</param>
    /// <param name="value">Número, si es válido.</param>
    /// <param name="allowNegative"><c>true</c> para admitir un signo menos inicial.</param>
    /// <returns><c>true</c> si es un número finito.</returns>
    public static bool TryParse(string? text, out double value, bool allowNegative = false)
    {
        value = double.NaN;
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return false;
        }

        int separators = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            char character = trimmed[i];
            if (character is ',' or '.')
            {
                separators++;
            }
            else if (character == '-' && i == 0 && allowNegative)
            {
                continue;
            }
            else if (!char.IsAsciiDigit(character))
            {
                return false;
            }
        }

        if (separators > 1)
        {
            return false;
        }

        NumberStyles styles = NumberStyles.AllowDecimalPoint | (allowNegative ? NumberStyles.AllowLeadingSign : NumberStyles.None);
        return double.TryParse(trimmed.Replace(',', '.'), styles, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    /// <summary>Interpreta el texto o devuelve <c>null</c>.</summary>
    /// <param name="text">Texto.</param>
    /// <param name="allowNegative"><c>true</c> para admitir negativos.</param>
    /// <returns>Número o <c>null</c>.</returns>
    public static double? ParseOrNull(string? text, bool allowNegative = false) =>
        TryParse(text, out double value, allowNegative) ? value : null;

    /// <summary>Texto para un campo: número con la cultura actual y sin separador de miles; vacío si es <c>null</c>.</summary>
    /// <param name="value">Número.</param>
    /// <returns>Texto.</returns>
    public static string Format(double? value) =>
        value is { } number && double.IsFinite(number) ? number.ToString("0.######", CultureInfo.CurrentCulture) : string.Empty;
}

/// <summary>Fórmulas de fila de la planilla DMIC-LFL-PE-01/F01 (INFORME-ECUACIONES §8.1 y §8.4). Funciones puras.</summary>
public static class RowCalculator
{
    private const double SecondsPerMinute = 60;

    /// <summary>
    /// Calcula la fila: cantidad bruta = N/KF (celdas <c>Q48</c>, <c>R48</c>), caudal = (N/KF)/t·60 (celda <c>Q53</c>) y
    /// frecuencia media por conteo = N/t.
    /// </summary>
    /// <param name="referencePulses">Pulsos del patrón.</param>
    /// <param name="underTestPulses">Pulsos del IBP.</param>
    /// <param name="gateSeconds">Tiempo real de compuerta [s].</param>
    /// <param name="referenceKFactor">KF del patrón.</param>
    /// <param name="underTestKFactor">KF del IBP.</param>
    /// <returns>Valores calculados.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si algún valor no es finito, los pulsos son negativos o KF/tiempo no son mayores que cero.</exception>
    public static RowComputation Compute(long referencePulses, long underTestPulses, double gateSeconds, double referenceKFactor, double underTestKFactor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(referencePulses);
        ArgumentOutOfRangeException.ThrowIfNegative(underTestPulses);
        EnsurePositive(gateSeconds, nameof(gateSeconds));
        EnsurePositive(referenceKFactor, nameof(referenceKFactor));
        EnsurePositive(underTestKFactor, nameof(underTestKFactor));

        double referenceQuantity = referencePulses / referenceKFactor;
        double underTestVolume = underTestPulses / underTestKFactor;
        return new RowComputation(
            referenceQuantity,
            underTestVolume,
            referenceQuantity / gateSeconds * SecondsPerMinute,
            underTestVolume / gateSeconds * SecondsPerMinute,
            referencePulses / gateSeconds,
            underTestPulses / gateSeconds);
    }

    private static void EnsurePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "Debe ser un número mayor que cero.");
        }
    }
}

/// <summary>Valida la configuración antes de iniciar: dice exactamente qué falta, en lenguaje del usuario.</summary>
public static class SeriesSettingsValidator
{
    /// <summary>Tiempo de medición mínimo [s].</summary>
    public const double MinGateSeconds = 0.5;

    /// <summary>Tiempo de medición máximo [s] (1 h).</summary>
    public const double MaxGateSeconds = 3600;

    /// <summary>Número máximo de medidas de una serie.</summary>
    public const int MaxRowCount = 30;

    /// <summary>Tiempo mínimo que pide el procedimiento DMIC-LFL-PE-04 (9.7) [s].</summary>
    public const double ProcedureMinGateSeconds = 120;

    /// <summary>Repeticiones mínimas que pide el procedimiento DMIC-LFL-PE-04 (9.7).</summary>
    public const int ProcedureMinRowCount = 4;

    /// <summary>Comprueba los valores escritos.</summary>
    /// <param name="referenceKFactorText">KF del patrón (texto).</param>
    /// <param name="underTestKFactorText">KF del IBP (texto).</param>
    /// <param name="gateSecondsText">T (texto).</param>
    /// <param name="rowCountText">N (texto).</param>
    /// <returns>Lista de problemas; vacía si todo es válido.</returns>
    public static IReadOnlyList<string> Validate(string? referenceKFactorText, string? underTestKFactorText, string? gateSecondsText, string? rowCountText)
    {
        var problems = new List<string>();
        AddKFactorProblem(problems, referenceKFactorText, "KF del patrón");
        AddKFactorProblem(problems, underTestKFactorText, "KF del IBP");

        if (string.IsNullOrWhiteSpace(gateSecondsText))
        {
            problems.Add("Falta el tiempo de medición T (en segundos).");
        }
        else if (!DecimalText.TryParse(gateSecondsText, out double gate) || gate < MinGateSeconds || gate > MaxGateSeconds)
        {
            problems.Add(string.Create(CultureInfo.CurrentCulture, $"El tiempo de medición T debe ser un número entre {MinGateSeconds:0.#} y {MaxGateSeconds:0} segundos."));
        }

        if (string.IsNullOrWhiteSpace(rowCountText))
        {
            problems.Add("Falta el número de medidas N.");
        }
        else if (!TryParseRowCount(rowCountText, out _))
        {
            problems.Add($"El número de medidas N debe ser un número entero entre 1 y {MaxRowCount}.");
        }

        return problems;
    }

    /// <summary>Interpreta N (entero entre 1 y <see cref="MaxRowCount"/>).</summary>
    /// <param name="text">Texto.</param>
    /// <param name="rowCount">Valor.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool TryParseRowCount(string? text, out int rowCount) =>
        int.TryParse((text ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out rowCount) && rowCount >= 1 && rowCount <= MaxRowCount;

    /// <summary>Avisos (no bloquean) cuando T o N son menores que lo que pide el procedimiento.</summary>
    /// <param name="settings">Configuración válida.</param>
    /// <returns>Avisos.</returns>
    public static IReadOnlyList<string> ProcedureNotes(SeriesSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var notes = new List<string>();
        if (settings.GateSeconds < ProcedureMinGateSeconds)
        {
            notes.Add($"El procedimiento DMIC-LFL-PE-04 pide un tiempo de prueba de al menos {ProcedureMinGateSeconds:0} s por repetición.");
        }

        if (settings.RowCount < ProcedureMinRowCount)
        {
            notes.Add($"El procedimiento DMIC-LFL-PE-04 pide al menos {ProcedureMinRowCount} repeticiones por caudal.");
        }

        return notes;
    }

    /// <summary>Explica por qué el contador no está listo para medir, o <c>null</c> si lo está.</summary>
    /// <param name="state">Estado del FCA3100.</param>
    /// <param name="lastError">Último error del equipo.</param>
    /// <returns>Mensaje o <c>null</c>.</returns>
    public static string? DescribeInstrumentProblem(InstrumentConnectionState state, string? lastError) => state switch
    {
        InstrumentConnectionState.Armed => null,
        InstrumentConnectionState.Disconnected => "El FCA3100 no está conectado: pulsa «Buscar» y después «Conectar».",
        InstrumentConnectionState.Connecting => "El FCA3100 todavía se está conectando: espera a que termine.",
        InstrumentConnectionState.Connected => "El FCA3100 está conectado pero sin armar: pulsa «Aplicar y armar».",
        _ => "El FCA3100 está en error" + (string.IsNullOrWhiteSpace(lastError) ? "" : $" ({lastError.TrimEnd('.')})") + ": vuelve a conectarlo y a armarlo.",
    };

    private static void AddKFactorProblem(List<string> problems, string? text, string name)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            problems.Add($"Falta el {name}.");
        }
        else if (!DecimalText.TryParse(text, out double value) || value <= 0)
        {
            problems.Add($"El {name} no es válido: escribe un número mayor que cero, con coma o punto decimal y sin separador de miles (por ejemplo 100,5).");
        }
    }
}

/// <summary>Comprueba que la serie se puede pasar al cálculo (botón «Siguiente» de la página 1).</summary>
public static class SeriesCompletionValidator
{
    /// <summary>Temperatura del agua máxima admitida [°C].</summary>
    public const double MaxTemperatureCelsius = 100;

    /// <summary>Presión de línea máxima admitida [kPa].</summary>
    public const double MaxPressureKilopascal = 10_000;

    /// <summary>Densidad mínima admitida [kg/m³].</summary>
    public const double MinDensity = 500;

    /// <summary>Densidad máxima admitida [kg/m³].</summary>
    public const double MaxDensity = 1500;

    /// <summary><c>true</c> si la temperatura es válida (mayor que 0 y hasta 100 °C).</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Resultado.</returns>
    public static bool IsValidTemperature(double? value) => value is > 0 and <= MaxTemperatureCelsius;

    /// <summary><c>true</c> si la presión de línea es válida (0 a 10 000 kPa).</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Resultado.</returns>
    public static bool IsValidPressure(double? value) => value is >= 0 and <= MaxPressureKilopascal;

    /// <summary><c>true</c> si la densidad es válida (500 a 1500 kg/m³).</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Resultado.</returns>
    public static bool IsValidDensity(double? value) => value is >= MinDensity and <= MaxDensity;

    /// <summary>
    /// Lista qué falta para poder calcular: filas por medir, la densidad del patrón (solo masa–volumen) y los campos
    /// manuales vacíos o no válidos, fila por fila.
    /// </summary>
    /// <param name="series">Serie.</param>
    /// <returns>Problemas; vacía si se puede avanzar.</returns>
    public static IReadOnlyList<string> Validate(SeriesDocument series)
    {
        ArgumentNullException.ThrowIfNull(series);
        var problems = new List<string>();
        List<SeriesRow> completed = series.CompletedRows.ToList();
        if (completed.Count == 0)
        {
            problems.Add("Todavía no hay ninguna fila medida: pulsa «Iniciar».");
            return problems;
        }

        int notMeasured = series.Rows.Count - completed.Count;
        if (notMeasured > 0)
        {
            problems.Add(notMeasured == 1
                ? "Falta 1 fila por medir: pulsa «Iniciar» para continuar o «Terminar» para cerrar la serie con las filas completas."
                : $"Faltan {notMeasured} filas por medir: pulsa «Iniciar» para continuar o «Terminar» para cerrar la serie con las filas completas.");
        }

        if (series.RequiresReferenceDensity && !IsValidDensity(series.ReferenceDensity))
        {
            problems.Add(series.ReferenceDensity is null
                ? "Falta la densidad del patrón (masa–volumen): escríbela junto a los KF, en kg/m³."
                : string.Create(CultureInfo.CurrentCulture, $"La densidad del patrón no es válida: escribe un valor entre {MinDensity:0} y {MaxDensity:0} kg/m³."));
        }

        foreach (SeriesRow row in completed)
        {
            var missing = new List<string>();
            AddIfInvalid(missing, IsValidTemperature(row.ReferenceTemperatureCelsius), "Temperatura patrón");
            AddIfInvalid(missing, IsValidTemperature(row.UnderTestTemperatureCelsius), "Temperatura IBP");
            AddIfInvalid(missing, IsValidPressure(row.ReferencePressureKilopascal), "Presión patrón");
            AddIfInvalid(missing, IsValidPressure(row.UnderTestPressureKilopascal), "Presión IBP");
            if (missing.Count > 0)
            {
                problems.Add($"Fila {row.Number}: falta o no es válido → {string.Join(", ", missing)}.");
            }
        }

        return problems;
    }

    private static void AddIfInvalid(List<string> missing, bool isValid, string name)
    {
        if (!isValid)
        {
            missing.Add(name);
        }
    }
}

/// <summary>
/// Comprueba que toda la calibración se puede pasar al cálculo (botón «Siguiente» de la página 1): aplica a cada punto las
/// reglas de <see cref="SeriesCompletionValidator"/> y dice en qué punto y fila falta cada dato. Con un solo contador los
/// mensajes son los de siempre; con «Ambos» la temperatura y la presión se piden una sola vez por fila (son del agua, las
/// mismas para los dos contadores) y cada contador necesita al menos una lectura completa por punto.
/// </summary>
public static class CalibrationCompletionValidator
{
    /// <summary>Lista qué falta en cada punto; con un solo punto los mensajes no llevan prefijo.</summary>
    /// <param name="calibration">Calibración.</param>
    /// <returns>Problemas; vacía si se puede avanzar.</returns>
    public static IReadOnlyList<string> Validate(CalibrationDocument calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        if (calibration.Points.Count == 0)
        {
            return ["Todavía no hay ninguna fila medida: pulsa «Iniciar»."];
        }

        if (calibration.Points.Count == 1)
        {
            return ValidatePoint(calibration, 0);
        }

        var problems = new List<string>();
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            int number = index + 1;
            if (!calibration.Points[index].HasMeasuredRows)
            {
                problems.Add($"Punto {number}: todavía no tiene filas medidas. Selecciónalo y pulsa «Iniciar», o quítalo con «Eliminar punto».");
                continue;
            }

            problems.AddRange(ValidatePoint(calibration, index).Select(problem => $"Punto {number} · {problem}"));
        }

        return problems;
    }

    /// <summary>Problemas de un punto (sin prefijo de punto).</summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="index">Índice del punto.</param>
    /// <returns>Problemas.</returns>
    private static List<string> ValidatePoint(CalibrationDocument calibration, int index)
    {
        FlowPointDocument point = calibration.Points[index];
        IReadOnlyList<CounterKind> counters = calibration.SelectedCounters;
        var problems = new List<string>();
        List<PointRow> measured = point.Rows.Where(row => row.HasCompletedReading).ToList();
        if (measured.Count == 0)
        {
            problems.Add("Todavía no hay ninguna fila medida: pulsa «Iniciar».");
            return problems;
        }

        if (counters.Count > 1)
        {
            foreach (CounterKind counter in counters.Where(counter => !point.CompletedReadingsFor(counter).Any()))
            {
                problems.Add($"Todavía no hay ninguna lectura completa del {CalibrationDocument.CounterName(counter)}: pulsa «Iniciar» para medir con él.");
            }
        }

        // Un punto terminado puede conservar filas con la lectura de un solo contador (el otro falló y se pulsó «Terminar»).
        int notMeasured = point.Rows.Count(row => !row.IsCompleted && !(point.IsFinished && row.HasCompletedReading));
        if (notMeasured > 0)
        {
            problems.Add(notMeasured == 1
                ? "Falta 1 fila por medir: pulsa «Iniciar» para continuar o «Terminar» para cerrar la serie con las filas completas."
                : $"Faltan {notMeasured} filas por medir: pulsa «Iniciar» para continuar o «Terminar» para cerrar la serie con las filas completas.");
        }

        if (calibration.RequiresReferenceDensity && !SeriesCompletionValidator.IsValidDensity(point.ReferenceDensity))
        {
            problems.Add(point.ReferenceDensity is null
                ? "Falta la densidad del patrón (masa–volumen): escríbela junto a los KF, en kg/m³."
                : string.Create(CultureInfo.CurrentCulture, $"La densidad del patrón no es válida: escribe un valor entre {SeriesCompletionValidator.MinDensity:0} y {SeriesCompletionValidator.MaxDensity:0} kg/m³."));
        }

        foreach (PointRow row in measured)
        {
            var missing = new List<string>();
            AddIfInvalid(missing, SeriesCompletionValidator.IsValidTemperature(row.ReferenceTemperatureCelsius), "Temperatura patrón");
            AddIfInvalid(missing, SeriesCompletionValidator.IsValidTemperature(row.UnderTestTemperatureCelsius), "Temperatura IBP");
            AddIfInvalid(missing, SeriesCompletionValidator.IsValidPressure(row.ReferencePressureKilopascal), "Presión patrón");
            AddIfInvalid(missing, SeriesCompletionValidator.IsValidPressure(row.UnderTestPressureKilopascal), "Presión IBP");
            if (missing.Count > 0)
            {
                problems.Add($"Fila {row.Number}: falta o no es válido → {string.Join(", ", missing)}.");
            }
        }

        return problems;
    }

    private static void AddIfInvalid(List<string> missing, bool isValid, string name)
    {
        if (!isValid)
        {
            missing.Add(name);
        }
    }
}
