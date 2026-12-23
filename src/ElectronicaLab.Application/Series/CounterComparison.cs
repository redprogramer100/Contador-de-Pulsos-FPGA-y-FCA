using ElectronicaLab.Application.Instruments.Counters;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Comparación entre el FCA3100 y el contador FPGA cuando la calibración mide con «Ambos» (ADR 0012, plan §8). Funciones
/// puras: no tocan el motor ni el borrador.
/// <list type="bullet">
/// <item>Por punto: MF y E de cada contador (si se pudo calcular) y las diferencias por fila.</item>
/// <item>Por fila (solo las simultáneas, con las dos lecturas completas): pulsos de cada uno, diferencia en pulsos y en %
/// = (N_FPGA − N_FCA)/N_FCA·100, frecuencia en ppm = (f_FPGA − f_FCA)/f_FCA·10⁶ (la del FPGA ya corregida con su factor) y
/// diferencia de arranque.</item>
/// <item>Validación (información secundaria): media y desviación estándar muestral de cada magnitud, «cumple» si
/// |media de ppm| ≤ tolerancia en patrón e IBP y la corrección sugerida.</item>
/// </list>
/// La diferencia de pulsos incluye f·(diferencia de arranque) y la incertidumbre del cierre de la compuerta del FCA3100 por el
/// PC: la comparación justa del FPGA es la de frecuencia.
/// </summary>
public static class CounterComparison
{
    /// <summary>Tolerancia por defecto de la validación [ppm] (la de <c>fpga.json</c> por defecto).</summary>
    public const double DefaultTolerancePpm = 50;

    /// <summary>Decimales de la corrección sugerida (resolución de 0,1 ppm).</summary>
    public const int SuggestedCorrectionDecimals = 1;

    private const double Percent = 100;
    private const double PartsPerMillion = 1e6;

    /// <summary>Construye la comparación (con o sin resultados del motor: en el paso 1 aún no hay MF).</summary>
    /// <param name="calibration">Calibración (debe ser «Ambos» para que haya filas que comparar).</param>
    /// <param name="calculations">Resultados por contador, o vacío si todavía no se calculó.</param>
    /// <param name="tolerancePpm">Tolerancia de la validación [ppm], mayor que cero.</param>
    /// <returns>Comparación por punto y validación.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Si la tolerancia no es un número mayor que cero.</exception>
    public static CounterComparisonReport Build(CalibrationDocument calibration, IReadOnlyList<CounterCalculation> calculations, double tolerancePpm = DefaultTolerancePpm)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(calculations);
        if (!double.IsFinite(tolerancePpm) || tolerancePpm <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerancePpm), tolerancePpm, "La tolerancia debe ser un número mayor que cero.");
        }

        CounterCalculation? fca = calculations.FirstOrDefault(calculation => calculation.Counter == CounterKind.Fca3100);
        CounterCalculation? fpga = calculations.FirstOrDefault(calculation => calculation.Counter == CounterKind.Fpga);
        var points = new List<CounterPointComparison>(calibration.Points.Count);
        var suggestions = new List<double>();
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            FlowPointDocument point = calibration.Points[index];
            var rows = new List<CounterRowDifference>();
            int nonSimultaneous = 0;
            foreach (PointRow row in point.Rows)
            {
                CounterRowDifference? difference = Difference(index + 1, row);
                if (difference is null)
                {
                    nonSimultaneous += row.HasCompletedReading ? 1 : 0;
                    continue;
                }

                rows.Add(difference);
                suggestions.AddRange(SuggestionsFor(row.ReadingFor(CounterKind.Fpga)!.TimeBaseCorrectionPpm, difference));
            }

            CalibrationOutcome? fcaOutcome = Outcome(fca, index);
            CalibrationOutcome? fpgaOutcome = Outcome(fpga, index);
            points.Add(new CounterPointComparison(
                index + 1, fcaOutcome?.MeterFactor, fpgaOutcome?.MeterFactor, fcaOutcome?.ErrorPercent, fpgaOutcome?.ErrorPercent, rows, nonSimultaneous));
        }

        List<CounterRowDifference> all = points.SelectMany(point => point.Rows).ToList();
        ValidationStatistic referencePpm = Statistic(all.Select(row => row.ReferenceFrequencyPpm));
        ValidationStatistic underTestPpm = Statistic(all.Select(row => row.UnderTestFrequencyPpm));
        var validation = new CounterValidationSummary(
            referencePpm,
            underTestPpm,
            Statistic(all.Select(row => row.ReferencePulsesDifferencePercent)),
            Statistic(all.Select(row => row.UnderTestPulsesDifferencePercent)),
            Statistic(all.Select(row => row.StartSkewMilliseconds)),
            tolerancePpm,
            WithinTolerance(referencePpm, underTestPpm, tolerancePpm),
            suggestions.Count == 0 ? null : RoundSuggestion(suggestions.Average()));
        return new CounterComparisonReport(points, validation);
    }

    /// <summary>Diferencia relativa (b − a)/a·escala, o <c>null</c> si <paramref name="a"/> es cero o falta un valor.</summary>
    /// <param name="a">Valor de referencia (FCA3100).</param>
    /// <param name="b">Valor comparado (FPGA).</param>
    /// <param name="scale">100 para %, 10⁶ para ppm.</param>
    /// <returns>Diferencia o <c>null</c>.</returns>
    public static double? RelativeDifference(double? a, double? b, double scale) =>
        a is { } reference && b is { } compared && double.IsFinite(reference) && double.IsFinite(compared) && reference != 0
            ? (compared - reference) / reference * scale
            : null;

    /// <summary>Media y desviación estándar muestral (n − 1) de los valores no nulos y finitos.</summary>
    /// <param name="values">Valores.</param>
    /// <returns>Estadística.</returns>
    public static ValidationStatistic Statistic(IEnumerable<double?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<double> list = values.Where(value => value is { } number && double.IsFinite(number)).Select(value => value!.Value).ToList();
        if (list.Count == 0)
        {
            return new ValidationStatistic(0, null, null);
        }

        double mean = list.Average();
        double? deviation = list.Count < 2 ? null : Math.Sqrt(list.Sum(value => (value - mean) * (value - mean)) / (list.Count - 1));
        return new ValidationStatistic(list.Count, mean, deviation);
    }

    /// <summary>Diferencia de una fila simultánea con las dos lecturas completas, o <c>null</c> si no se puede comparar.</summary>
    private static CounterRowDifference? Difference(int pointNumber, PointRow row)
    {
        if (row.StartSkewMilliseconds is null
            || row.ReadingFor(CounterKind.Fca3100) is not { IsCompleted: true } fca
            || row.ReadingFor(CounterKind.Fpga) is not { IsCompleted: true } fpga)
        {
            return null;
        }

        return new CounterRowDifference(
            pointNumber,
            row.Number,
            fca.ReferencePulses,
            fpga.ReferencePulses,
            fca.UnderTestPulses,
            fpga.UnderTestPulses,
            RelativeDifference(fca.ReferencePulses, fpga.ReferencePulses, Percent),
            RelativeDifference(fca.UnderTestPulses, fpga.UnderTestPulses, Percent),
            fca.GateSeconds,
            fpga.GateSeconds,
            row.StartSkewMilliseconds,
            RelativeDifference(fca.ReferenceFrequencyHz, fpga.ReferenceFrequencyHz, PartsPerMillion),
            RelativeDifference(fca.UnderTestFrequencyHz, fpga.UnderTestFrequencyHz, PartsPerMillion));
    }

    /// <summary>
    /// Factor que anularía la diferencia de frecuencia de la fila: con f_corregida = f_FPGA/(1 + p·10⁻⁶), la diferencia
    /// medida d ≈ e − p (e = error real de la base de tiempo), así que el factor correcto es p + d.
    /// </summary>
    private static IEnumerable<double> SuggestionsFor(double appliedPpm, CounterRowDifference row)
    {
        if (row.ReferenceFrequencyPpm is { } reference)
        {
            yield return appliedPpm + reference;
        }

        if (row.UnderTestFrequencyPpm is { } underTest)
        {
            yield return appliedPpm + underTest;
        }
    }

    private static bool? WithinTolerance(ValidationStatistic reference, ValidationStatistic underTest, double tolerancePpm)
    {
        List<double> means = new[] { reference.Mean, underTest.Mean }.Where(mean => mean is not null).Select(mean => mean!.Value).ToList();
        return means.Count == 0 ? null : means.All(mean => Math.Abs(mean) <= tolerancePpm);
    }

    private static double RoundSuggestion(double value) => Math.Round(value, SuggestedCorrectionDecimals, MidpointRounding.AwayFromZero);

    private static CalibrationOutcome? Outcome(CounterCalculation? calculation, int index) =>
        calculation is not null && index < calculation.Points.Count && calculation.Points[index].Outcome is { IsValid: true } outcome ? outcome : null;
}
