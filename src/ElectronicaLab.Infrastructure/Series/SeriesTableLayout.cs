using System.Globalization;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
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

    /// <summary>
    /// Cabecera de la columna con el contador: al final de cada línea del CSV (para no mover las columnas que lee otro
    /// programa) y después de «Punto» en el resumen con «Ambos».
    /// </summary>
    public const string CounterColumn = "Contador";

    /// <summary>Columnas añadidas al final de las hojas de mediciones cuando se mide con el FPGA (trazabilidad del ADR 0012).</summary>
    public static IReadOnlyList<string> CounterTraceHeaders { get; } =
    [
        "Tiempo del equipo sin corregir [s]",
        "Corrección de base de tiempo [ppm]",
        "Apertura de la compuerta (hora del PC)",
        "Diferencia de arranque FPGA − FCA3100 [ms]",
    ];

    /// <summary>Texto del contador en el CSV y en las tablas: «FCA3100» o «FPGA».</summary>
    /// <param name="counter">Contador.</param>
    /// <returns>Texto.</returns>
    public static string CounterCode(CounterKind counter) => counter == CounterKind.Fpga ? "FPGA" : "FCA3100";

    /// <summary>Sufijo de las hojas por contador con «Ambos» (« FCA» o « FPGA»); vacío con un solo contador.</summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="counter">Contador.</param>
    /// <returns>Sufijo.</returns>
    public static string SheetSuffix(CalibrationDocument calibration, CounterKind counter)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        return calibration.Counters != CounterSelection.Both ? string.Empty : counter == CounterKind.Fpga ? " FPGA" : " FCA";
    }

    /// <summary><c>true</c> si las hojas de mediciones llevan las columnas de trazabilidad (siempre que se mide con el FPGA).</summary>
    /// <param name="calibration">Calibración.</param>
    /// <returns>Resultado.</returns>
    public static bool HasCounterTrace(CalibrationDocument calibration) => calibration.Counters != CounterSelection.Fca3100;

    /// <summary>Valores de trazabilidad de una lectura (en el orden de <see cref="CounterTraceHeaders"/>).</summary>
    /// <param name="row">Fila.</param>
    /// <param name="counter">Contador.</param>
    /// <returns>Valores.</returns>
    public static IReadOnlyList<object?> CounterTraceValues(PointRow row, CounterKind counter)
    {
        ArgumentNullException.ThrowIfNull(row);
        CounterReading? reading = row.ReadingFor(counter);
        bool measured = reading is { IsCompleted: true };
        return
        [
            measured ? reading!.RawGateSeconds : null,
            measured ? reading!.TimeBaseCorrectionPpm : null,
            measured && reading!.StartedAt is { } started ? started.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.CurrentCulture) : null,
            row.StartSkewMilliseconds,
        ];
    }

    /// <summary>Valor de los metadatos del FPGA cuando la medición no guardó su configuración (borrador de la v3.0).</summary>
    public const string NotRecordedText = "— (no registrado al medir, borrador de la v3.0)";

    /// <summary>
    /// Prefijo de los metadatos del FPGA cuando un borrador de la v3.0 se reanudó en la v3.1: las filas anteriores se
    /// midieron sin registrar la configuración; los valores que siguen valen solo para las filas nuevas (QA7-002).
    /// </summary>
    public const string MixedNotRecordedText = "— (no registrado para las filas medidas en la v3.0)";

    /// <summary>Clave de los metadatos: filtro de ruido del canal del patrón del FPGA [ns].</summary>
    public const string FpgaReferenceFilterKey = "Filtro de ruido del FPGA, patrón [ns]";

    /// <summary>Clave de los metadatos: filtro de ruido del canal del IBP del FPGA [ns].</summary>
    public const string FpgaUnderTestFilterKey = "Filtro de ruido del FPGA, IBP [ns]";

    /// <summary>Clave de los metadatos: canal, fuente y flanco del patrón en el FPGA.</summary>
    public const string FpgaReferenceInputKey = "Entrada del FPGA, patrón";

    /// <summary>Clave de los metadatos: canal, fuente y flanco del IBP en el FPGA.</summary>
    public const string FpgaUnderTestInputKey = "Entrada del FPGA, IBP";

    /// <summary>
    /// Líneas de cabecera comunes a toda la calibración (clave, valor). Con un solo FCA3100 son las de siempre; con el FPGA
    /// se añade su factor de corrección y, con «Ambos», la identidad del segundo contador. «Equipo» es el primer contador.
    /// </summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="header">Cabecera (identidad del FCA3100).</param>
    /// <param name="counters">Identidad y ppm de los contadores elegidos (puede estar vacía).</param>
    /// <returns>Pares clave/valor.</returns>
    public static IReadOnlyList<(string Key, object? Value)> DocumentHeader(CalibrationDocument calibration, ExportHeader header, IReadOnlyList<CounterExportInfo> counters)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(counters);
        SeriesSettings settings = calibration.Settings;
        IReadOnlyList<CounterKind> selected = calibration.SelectedCounters;
        var lines = new List<(string Key, object? Value)>
        {
            ("Fecha", header.ExportedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.CurrentCulture)),
            ("Usuario", header.UserName),
            ("Método", MethodText(settings.Method)),
            ($"KF del patrón [{SeriesUnits.ReferenceKFactor(settings.Method)}]", settings.ReferenceKFactor),
            ("KF del IBP [pulsos/L]", settings.UnderTestKFactor),
            ("Tiempo de medición T [s]", settings.GateSeconds),
            ("Número de medidas N", (long)settings.RowCount),
            ("Puntos de caudal", (long)calibration.Points.Count),
            ("Equipo", InstrumentText(selected[0], header, counters)),
        };
        if (selected.Count > 1)
        {
            lines.Add(("Contadores", "FCA3100 y contador FPGA a la vez (mismas señales)"));
            lines.Add(("Segundo contador", InstrumentText(selected[1], header, counters)));
        }

        if (selected.Contains(CounterKind.Fpga))
        {
            lines.Add(("Corrección de base de tiempo del FPGA [ppm]", FpgaCorrectionText(calibration, counters)));
        }

        return lines;
    }

    /// <summary>
    /// Metadatos de trazabilidad del FPGA (filtro de ruido en ns y entrada de cada canal), o ninguno si no se usa el FPGA.
    /// En el Excel van al final del bloque de «Resumen»; en el CSV, al final del archivo, para que la cabecera y la tabla
    /// de datos empiecen en la misma línea que en la v3.0 (otros programas leen esos CSV).
    /// </summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="counters">Identidad y configuración actual de los contadores elegidos (puede estar vacía).</param>
    /// <returns>Pares clave/valor.</returns>
    public static IReadOnlyList<(string Key, object? Value)> FpgaTraceHeader(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(counters);
        if (!calibration.SelectedCounters.Contains(CounterKind.Fpga))
        {
            return [];
        }

        FpgaTraceSource source = FpgaTraces(calibration, counters);
        if (source.NotRecorded)
        {
            return
            [
                (FpgaReferenceFilterKey, NotRecordedText),
                (FpgaUnderTestFilterKey, NotRecordedText),
                (FpgaReferenceInputKey, NotRecordedText),
                (FpgaUnderTestInputKey, NotRecordedText),
            ];
        }

        IReadOnlyList<FpgaMeasurementTrace> traces = source.Traces;
        return
        [
            (FpgaReferenceFilterKey, Mixed(source, FilterValue(traces.Select(trace => trace.Reference)))),
            (FpgaUnderTestFilterKey, Mixed(source, FilterValue(traces.Select(trace => trace.UnderTest)))),
            (FpgaReferenceInputKey, Mixed(source, InputText(traces.Select(trace => trace.Reference)))),
            (FpgaUnderTestInputKey, Mixed(source, InputText(traces.Select(trace => trace.UnderTest)))),
        ];
    }

    /// <summary>
    /// Con filas de la v3.0 sin traza, el valor empieza por <see cref="MixedNotRecordedText"/> (texto, no número: así un
    /// programa que lea el filtro como número no toma el de las filas nuevas por el de todas).
    /// </summary>
    private static object Mixed(FpgaTraceSource source, object value) =>
        source.HasUnrecordedRows ? MixedNotRecordedText + "; " + Convert.ToString(value, CultureInfo.CurrentCulture) : value;

    /// <summary>Cabecera del Excel («Resumen»): <see cref="DocumentHeader"/> seguida de <see cref="FpgaTraceHeader"/>.</summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="header">Cabecera (identidad del FCA3100).</param>
    /// <param name="counters">Identidad y ppm de los contadores elegidos (puede estar vacía).</param>
    /// <returns>Pares clave/valor.</returns>
    public static IReadOnlyList<(string Key, object? Value)> SummaryHeader(CalibrationDocument calibration, ExportHeader header, IReadOnlyList<CounterExportInfo> counters) =>
        [.. DocumentHeader(calibration, header, counters), .. FpgaTraceHeader(calibration, counters)];

    /// <summary>
    /// Configuraciones del FPGA de la calibración: las guardadas al pulsar «Iniciar». Sin traza guardada (borrador de la
    /// v3.0): si ya hay lecturas del FPGA, no se sabe con qué filtro se midieron (QA6-001: la configuración de ahora no
    /// vale); si aún no hay, la aplicada ahora es la que se usará (igual que el factor ppm).
    /// </summary>
    private static FpgaTraceSource FpgaTraces(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters)
    {
        IReadOnlyList<FpgaMeasurementTrace> saved = calibration.FpgaConfigurations ?? [];
        if (saved.Count > 0)
        {
            return new FpgaTraceSource(saved, NotRecorded: false, calibration.HasUnrecordedFpgaRows);
        }

        if (calibration.Points.Any(point => point.CompletedReadingsFor(CounterKind.Fpga).Any()))
        {
            return new FpgaTraceSource([], NotRecorded: true);
        }

        return counters.FirstOrDefault(info => info.Counter == CounterKind.Fpga)?.FpgaConfiguration is { } current
            ? new FpgaTraceSource([current], NotRecorded: false)
            : new FpgaTraceSource([], NotRecorded: false);
    }

    /// <summary>Filtro [ns]: un número si fue siempre el mismo (para otros programas), o los valores separados por «; ».</summary>
    private static object FilterValue(IEnumerable<FpgaChannelSettings> channels)
    {
        List<long> values = channels.Select(channel => (long)channel.FilterCycles * FpgaNoiseFilter.CycleNanoseconds).Distinct().ToList();
        return values.Count switch
        {
            0 => "—",
            1 => values[0],
            _ => string.Join("; ", values.Select(value => value.ToString(CultureInfo.CurrentCulture))),
        };
    }

    private static string InputText(IEnumerable<FpgaChannelSettings> channels)
    {
        List<string> values = channels.Select(FpgaBoardDescriptions.DescribeInput).Distinct().ToList();
        return values.Count == 0 ? "—" : string.Join("; ", values);
    }

    /// <summary>
    /// Líneas propias de un punto: etiqueta, densidad del patrón (solo masa–volumen; un valor por punto, celda
    /// <c>'Protocol RP'!G21</c> de cada bloque), ambiente inicial y final, filas completas y si está terminado.
    /// </summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="index">Índice del punto.</param>
    /// <param name="counter">Contador cuyas filas se cuentan.</param>
    /// <returns>Pares clave/valor.</returns>
    public static IReadOnlyList<(string Key, object? Value)> PointHeader(CalibrationDocument calibration, int index, CounterKind counter)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        FlowPointDocument point = calibration.Points[index];
        var lines = new List<(string Key, object? Value)> { ("Punto", CalibrationDocument.PointLabel(index + 1, point.MeanUnderTestFlowFor(counter))) };
        if (calibration.SelectedCounters.Count > 1)
        {
            lines.Add((CounterColumn, CalibrationDocument.CounterName(counter)));
        }

        if (calibration.RequiresReferenceDensity)
        {
            lines.Add(($"Densidad del patrón [{SeriesUnits.Density}]", point.ReferenceDensity));
        }

        lines.Add(("Ambiente inicial (T [°C] / HR [%] / P [hPa])", DescribeAmbient(point.AmbientInitial)));
        lines.Add(("Ambiente final (T [°C] / HR [%] / P [hPa])", DescribeAmbient(point.AmbientFinal)));
        lines.Add(("Filas completas", (long)point.CompletedReadingsFor(counter).Count()));
        lines.Add(("Punto terminado", point.IsFinished ? "Sí" : "No"));
        return lines;
    }

    /// <summary>Cabeceras de la tabla de resumen de las mediciones (un renglón por punto y, con «Ambos», por contador).</summary>
    /// <param name="calibration">Calibración.</param>
    /// <returns>Cabeceras.</returns>
    public static IReadOnlyList<string> MeasurementSummaryHeaders(CalibrationDocument calibration)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        var headers = new List<string> { PointColumn };
        if (calibration.SelectedCounters.Count > 1)
        {
            headers.Add(CounterColumn);
        }

        headers.AddRange(["Etiqueta", "Filas completas", "Filas", "Caudal IBP medio [L/min]", $"Caudal patrón medio [{SeriesUnits.ReferenceFlow(calibration.Settings.Method)}]"]);
        if (calibration.RequiresReferenceDensity)
        {
            headers.Add($"Densidad del patrón [{SeriesUnits.Density}]");
        }

        headers.Add("Terminado");
        return headers;
    }

    /// <summary>Renglón de resumen de las mediciones de un punto con un contador.</summary>
    /// <param name="calibration">Calibración.</param>
    /// <param name="index">Índice del punto.</param>
    /// <param name="counter">Contador.</param>
    /// <returns>Valores en el orden de <see cref="MeasurementSummaryHeaders"/>.</returns>
    public static IReadOnlyList<object?> MeasurementSummaryValues(CalibrationDocument calibration, int index, CounterKind counter)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        FlowPointDocument point = calibration.Points[index];
        List<CounterReading> completed = point.CompletedReadingsFor(counter).ToList();
        List<double> referenceFlows = completed.Select(reading => reading.Computed!.ReferenceFlowPerMinute).ToList();
        double? meanFlow = point.MeanUnderTestFlowFor(counter);
        var values = new List<object?> { (long)(index + 1) };
        if (calibration.SelectedCounters.Count > 1)
        {
            values.Add(CounterCode(counter));
        }

        values.AddRange(
        [
            CalibrationDocument.PointLabel(index + 1, meanFlow),
            (long)completed.Count,
            (long)point.Rows.Count,
            meanFlow,
            referenceFlows.Count == 0 ? null : referenceFlows.Average(),
        ]);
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

    /// <summary>Identidad de un contador para la cabecera (con el aviso de simulador).</summary>
    private static string InstrumentText(CounterKind counter, ExportHeader header, IReadOnlyList<CounterExportInfo> counters)
    {
        // El FCA3100 sale de la cabecera, como siempre; el FPGA, de su información de exportación.
        CounterExportInfo? info = counters.FirstOrDefault(candidate => candidate.Counter == counter);
        (string? identity, bool simulated) = counter == CounterKind.Fca3100
            ? (header.InstrumentText, header.IsSimulated)
            : (info?.InstrumentText, info?.IsSimulated ?? false);
        string text = string.IsNullOrWhiteSpace(identity)
            ? counter == CounterKind.Fpga ? "Contador FPGA no conectado" : "Contador FCA3100 no conectado"
            : identity;
        return simulated ? text + " (SIMULADOR: datos no válidos para calibrar)" : text;
    }

    /// <summary>Factor ppm con que se midieron las lecturas del FPGA (o el configurado si aún no hay lecturas).</summary>
    private static string FpgaCorrectionText(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters)
    {
        List<double> used = calibration.Points
            .SelectMany(point => point.CompletedReadingsFor(CounterKind.Fpga))
            .Select(reading => reading.TimeBaseCorrectionPpm)
            .Distinct()
            .Order()
            .ToList();
        if (used.Count == 0 && counters.FirstOrDefault(info => info.Counter == CounterKind.Fpga)?.TimeBaseCorrectionPpm is { } configured)
        {
            used.Add(configured);
        }

        return used.Count == 0 ? "—" : string.Join("; ", used.Select(ppm => ppm.ToString("0.###", CultureInfo.CurrentCulture)));
    }

    private static string StatusText(SeriesRowStatus status) => status switch
    {
        SeriesRowStatus.Completed => "Completa",
        SeriesRowStatus.Running => "Midiendo",
        SeriesRowStatus.Invalid => "Inválida",
        _ => "Pendiente",
    };

    /// <summary>
    /// Configuraciones del FPGA para los metadatos, o <c>NotRecorded</c> si se midió sin guardarlas. <c>HasUnrecordedRows</c>:
    /// hay además filas de la v3.0 sin traza (las configuraciones valen solo para las filas nuevas).
    /// </summary>
    private sealed record FpgaTraceSource(IReadOnlyList<FpgaMeasurementTrace> Traces, bool NotRecorded, bool HasUnrecordedRows = false);
}
