using System.Globalization;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Infrastructure.Series;

/// <summary>
/// Columnas de la tabla de mediciones exportada (mismas que en pantalla, en el mismo orden, más los datos internos:
/// tiempo real de compuerta y frecuencia media por conteo N/t). Lo comparten el CSV y el Excel.
/// </summary>
internal static class SeriesTableLayout
{
    /// <summary>Cabeceras con unidades.</summary>
    /// <param name="method">Método (decide las unidades del patrón).</param>
    /// <returns>Cabeceras.</returns>
    public static IReadOnlyList<string> Headers(CalibrationMethod method)
    {
        var headers = new List<string>
        {
            "N.º",
            "Estado",
            $"Caudal patrón [{SeriesUnits.ReferenceFlow(method)}]",
            "Caudal IBP [L/min]",
            $"Frecuencia patrón [{SeriesUnits.Frequency}]",
            $"Frecuencia IBP [{SeriesUnits.Frequency}]",
            "Pulsos patrón",
            "Pulsos IBP",
            $"{SeriesUnits.ReferenceQuantityLabel(method)} [{SeriesUnits.ReferenceQuantity(method)}]",
            "Volumen IBP [L]",
            $"Temperatura patrón [{SeriesUnits.Temperature}]",
            $"Temperatura IBP [{SeriesUnits.Temperature}]",
            $"Presión patrón [{SeriesUnits.Pressure}]",
            $"Presión IBP [{SeriesUnits.Pressure}]",
            "Tiempo de compuerta [s]",
            $"Frecuencia patrón N/t [{SeriesUnits.Frequency}]",
            $"Frecuencia IBP N/t [{SeriesUnits.Frequency}]",
            "Nota",
        };
        return headers;
    }

    /// <summary>Valores de una fila: <c>double?</c>, <c>long</c> o <c>string</c> (<c>null</c> = celda vacía).</summary>
    /// <param name="row">Fila.</param>
    /// <returns>Valores en el orden de <see cref="Headers"/>.</returns>
    public static IReadOnlyList<object?> Values(SeriesRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        RowComputation? computed = row.IsCompleted ? row.Computed : null;
        bool measured = row.IsCompleted;
        var values = new List<object?>
        {
            (long)row.Number,
            StatusText(row.Status),
            computed?.ReferenceFlowPerMinute,
            computed?.UnderTestFlowLitersPerMinute,
            measured ? row.ReferenceFrequencyHz : null,
            measured ? row.UnderTestFrequencyHz : null,
            measured ? row.ReferencePulses : null,
            measured ? row.UnderTestPulses : null,
            computed?.ReferenceQuantity,
            computed?.UnderTestVolumeLiters,
            row.ReferenceTemperatureCelsius,
            row.UnderTestTemperatureCelsius,
            row.ReferencePressureKilopascal,
            row.UnderTestPressureKilopascal,
            measured ? row.GateSeconds : null,
            computed?.ReferenceFrequencyByCountHz,
            computed?.UnderTestFrequencyByCountHz,
            row.Note,
        };
        return values;
    }

    /// <summary>Cabecera de la columna con el número de punto (CSV y hoja de resumen).</summary>
    public const string PointColumn = "Punto";

    /// <summary>Líneas de cabecera comunes a toda la calibración (clave, valor).</summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="header">Cabecera.</param>
    /// <returns>Pares clave/valor.</returns>
    public static IReadOnlyList<(string Key, object? Value)> DocumentHeader(CalibrationDocument calibration, ExportHeader header)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(header);
        SeriesSettings settings = calibration.Settings;
        return
        [
            ("Fecha", header.ExportedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.CurrentCulture)),
            ("Usuario", header.UserName),
            ("Método", MethodText(settings.Method)),
            ($"KF del patrón [{SeriesUnits.ReferenceKFactor(settings.Method)}]", settings.ReferenceKFactor),
            ("KF del IBP [pulsos/L]", settings.UnderTestKFactor),
            ("Tiempo de medición T [s]", settings.GateSeconds),
            ("Número de medidas N", (long)settings.RowCount),
            ("Puntos de caudal", (long)calibration.Points.Count),
            ("Equipo", InstrumentText(header)),
        ];
    }

    /// <summary>
    /// Líneas propias de un punto: etiqueta, densidad del patrón (solo masa–volumen; un valor por punto, celda
    /// <c>'Protocol RP'!G21</c> de cada bloque), ambiente inicial y final, filas completas y si está terminado.
    /// </summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="index">Índice del punto.</param>
    /// <returns>Pares clave/valor.</returns>
    public static IReadOnlyList<(string Key, object? Value)> PointHeader(CalibrationDocument calibration, int index)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        FlowPointDocument point = calibration.Points[index];
        var lines = new List<(string Key, object? Value)> { ("Punto", CalibrationDocument.PointLabel(index + 1, point.MeanUnderTestFlow)) };
        if (calibration.RequiresReferenceDensity)
        {
            lines.Add(($"Densidad del patrón [{SeriesUnits.Density}]", point.ReferenceDensity));
        }

        lines.Add(("Ambiente inicial (T [°C] / HR [%] / P [hPa])", DescribeAmbient(point.AmbientInitial)));
        lines.Add(("Ambiente final (T [°C] / HR [%] / P [hPa])", DescribeAmbient(point.AmbientFinal)));
        lines.Add(("Filas completas", (long)point.CompletedRows.Count()));
        lines.Add(("Punto terminado", point.IsFinished ? "Sí" : "No"));
        return lines;
    }

    /// <summary>Cabeceras de la tabla de resumen de las mediciones (un renglón por punto).</summary>
    /// <param name="calibration">Calibración.</param>
    /// <returns>Cabeceras.</returns>
    public static IReadOnlyList<string> MeasurementSummaryHeaders(CalibrationDocument calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        var headers = new List<string> { PointColumn, "Etiqueta", "Filas completas", "Filas", "Caudal IBP medio [L/min]", $"Caudal patrón medio [{SeriesUnits.ReferenceFlow(calibration.Settings.Method)}]" };
        if (calibration.RequiresReferenceDensity)
        {
            headers.Add($"Densidad del patrón [{SeriesUnits.Density}]");
        }

        headers.Add("Terminado");
        return headers;
    }

    /// <summary>Renglón de resumen de las mediciones de un punto.</summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="index">Índice del punto.</param>
    /// <returns>Valores en el orden de <see cref="MeasurementSummaryHeaders"/>.</returns>
    public static IReadOnlyList<object?> MeasurementSummaryValues(CalibrationDocument calibration, int index)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        FlowPointDocument point = calibration.Points[index];
        List<double> referenceFlows = point.CompletedRows.Select(row => row.Computed!.ReferenceFlowPerMinute).ToList();
        var values = new List<object?>
        {
            (long)(index + 1),
            CalibrationDocument.PointLabel(index + 1, point.MeanUnderTestFlow),
            (long)point.CompletedRows.Count(),
            (long)point.Rows.Count,
            point.MeanUnderTestFlow,
            referenceFlows.Count == 0 ? null : referenceFlows.Average(),
        };
        if (calibration.RequiresReferenceDensity)
        {
            values.Add(point.ReferenceDensity);
        }

        values.Add(point.IsFinished ? "Sí" : "No");
        return values;
    }

    /// <summary>Ambiente en texto («T / HR / P») o «No indicado».</summary>
    /// <param name="reading">Lectura.</param>
    /// <returns>Texto.</returns>
    public static string DescribeAmbient(AmbientReading? reading) => reading is null
        ? "No indicado"
        : string.Create(CultureInfo.CurrentCulture, $"{reading.TemperatureCelsius:0.0} / {reading.HumidityPercent:0.0} / {reading.PressureHectopascal:0.0}");

    /// <summary>Método en texto.</summary>
    /// <param name="method">Método.</param>
    /// <returns>Texto.</returns>
    public static string MethodText(CalibrationMethod method) =>
        method == CalibrationMethod.MassVolume ? "Masa–volumen (patrón másico)" : "Volumen–volumen (patrón volumétrico)";

    private static string InstrumentText(ExportHeader header)
    {
        string text = string.IsNullOrWhiteSpace(header.InstrumentText) ? "Contador FCA3100 no conectado" : header.InstrumentText;
        return header.IsSimulated ? text + " (SIMULADOR: datos no válidos para calibrar)" : text;
    }

    private static string StatusText(SeriesRowStatus status) => status switch
    {
        SeriesRowStatus.Completed => "Completa",
        SeriesRowStatus.Running => "Midiendo",
        SeriesRowStatus.Invalid => "Inválida",
        _ => "Pendiente",
    };
}
