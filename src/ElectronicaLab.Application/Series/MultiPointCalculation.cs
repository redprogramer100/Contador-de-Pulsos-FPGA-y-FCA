using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Application.Series;

/// <summary>Resultado del cálculo de un punto de caudal.</summary>
/// <param name="Number">Número del punto (1..10).</param>
/// <param name="Label">Etiqueta automática («Punto k · Q = … L/min»).</param>
/// <param name="Series">Serie del punto (configuración común + filas y densidad del punto).</param>
/// <param name="Inputs">Datos del cálculo del punto (los comunes + el ambiente inicial y final del punto).</param>
/// <param name="Outcome">Resultado del motor, o <c>null</c> si no se pudo calcular.</param>
/// <param name="ErrorMessage">Por qué no se pudo calcular (para el usuario), o <c>null</c>.</param>
public sealed record PointCalculation(int Number, string Label, SeriesDocument Series, CalibrationInputs Inputs, CalibrationOutcome? Outcome, string? ErrorMessage)
{
    /// <summary><c>true</c> si el motor calculó el punto.</summary>
    public bool IsValid => Outcome is { IsValid: true };
}

/// <summary>
/// Calcula todos los puntos de una calibración. Cada punto es un bloque independiente de la planilla (sus filas, su
/// densidad del patrón y su ambiente), por eso se ejecuta el motor una vez por punto con <see cref="ICalibrationCalculator.Calculate"/>:
/// las fórmulas son exactamente las de una serie. Con dos contadores se repite el mismo bucle para cada uno con su
/// proyección <see cref="CalibrationDocument.PointSeries(int, CounterKind)"/> (ADR 0012): el motor no cambia.
/// </summary>
public static class MultiPointCalculation
{
    /// <summary>Mensaje cuando el motor devuelve un punto no válido.</summary>
    public const string EngineFailedMessage = "El motor no pudo calcular el punto con estos datos. Revisa los avisos.";

    /// <summary>Calcula cada punto con el primer contador de la selección (FCA3100 con «Ambos»).</summary>
    /// <param name="calculator">Motor.</param>
    /// <param name="calibration">Calibración.</param>
    /// <param name="inputs">Datos comunes (patrón, sensores, T. de referencia, k, piso); su ambiente se ignora: se usa el de cada punto.</param>
    /// <param name="library">Biblioteca de instrumentos.</param>
    /// <returns>Un resultado por punto, en orden.</returns>
    public static IReadOnlyList<PointCalculation> CalculateAll(
        this ICalibrationCalculator calculator,
        CalibrationDocument calibration,
        CalibrationInputs inputs,
        BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        return calculator.CalculateFor(calibration, calibration.SelectedCounters[0], inputs, library).Points;
    }

    /// <summary>Calcula cada punto para cada contador de la selección, en el orden FCA3100, FPGA.</summary>
    /// <param name="calculator">Motor.</param>
    /// <param name="calibration">Calibración.</param>
    /// <param name="inputs">Datos comunes (su ambiente se ignora: se usa el de cada punto).</param>
    /// <param name="library">Biblioteca de instrumentos.</param>
    /// <returns>Un resultado por contador.</returns>
    public static IReadOnlyList<CounterCalculation> CalculateAllCounters(
        this ICalibrationCalculator calculator,
        CalibrationDocument calibration,
        CalibrationInputs inputs,
        BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        return calibration.SelectedCounters.Select(counter => calculator.CalculateFor(calibration, counter, inputs, library)).ToList();
    }

    /// <summary>Calcula cada punto con las lecturas de un contador; un punto que no se puede calcular no impide calcular los demás.</summary>
    /// <param name="calculator">Motor.</param>
    /// <param name="calibration">Calibración.</param>
    /// <param name="counter">Contador.</param>
    /// <param name="inputs">Datos comunes.</param>
    /// <param name="library">Biblioteca de instrumentos.</param>
    /// <returns>Resultado del contador.</returns>
    public static CounterCalculation CalculateFor(
        this ICalibrationCalculator calculator,
        CalibrationDocument calibration,
        CounterKind counter,
        CalibrationInputs inputs,
        BibliotecaInstrumentos library)
    {
        ArgumentNullException.ThrowIfNull(calculator);
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(library);

        var results = new List<PointCalculation>(calibration.Points.Count);
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            FlowPointDocument point = calibration.Points[index];
            SeriesDocument series = calibration.PointSeries(index, counter);
            CalibrationInputs pointInputs = inputs with { AmbientInitial = point.AmbientInitial, AmbientFinal = point.AmbientFinal };
            string label = CalibrationDocument.PointLabel(index + 1, point.MeanUnderTestFlowFor(counter));
            try
            {
                CalibrationOutcome outcome = calculator.Calculate(series, pointInputs, library);
                results.Add(new PointCalculation(index + 1, label, series, pointInputs, outcome, outcome.IsValid ? null : EngineFailedMessage));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                // Mensajes para el usuario (qué falta o qué patrón no sirve); el resto de puntos se sigue calculando.
                results.Add(new PointCalculation(index + 1, label, series, pointInputs, null, ex.Message));
            }
        }

        return new CounterCalculation(counter, results);
    }
}
