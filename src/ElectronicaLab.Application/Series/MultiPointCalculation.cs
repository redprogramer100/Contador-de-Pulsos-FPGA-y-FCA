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
/// las fórmulas son exactamente las de una serie.
/// </summary>
public static class MultiPointCalculation
{
    /// <summary>Mensaje cuando el motor devuelve un punto no válido.</summary>
    public const string EngineFailedMessage = "El motor no pudo calcular el punto con estos datos. Revisa los avisos.";

    /// <summary>Calcula cada punto; un punto que no se puede calcular no impide calcular los demás.</summary>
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
        ArgumentNullException.ThrowIfNull(calculator);
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(library);

        var results = new List<PointCalculation>(calibration.Points.Count);
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            FlowPointDocument point = calibration.Points[index];
            SeriesDocument series = calibration.PointSeries(index);
            CalibrationInputs pointInputs = inputs with { AmbientInitial = point.AmbientInitial, AmbientFinal = point.AmbientFinal };
            string label = CalibrationDocument.PointLabel(index + 1, point.MeanUnderTestFlow);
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

        return results;
    }
}
