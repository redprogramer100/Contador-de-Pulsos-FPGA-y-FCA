using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Calculo;
using ElectronicaLab.Infrastructure.Series.Charts;

namespace ElectronicaLab.Infrastructure.Series;

/// <summary>
/// Exporta la calibración a <c>.xlsx</c> (ClosedXML, licencia MIT; gráficas nativas con DocumentFormat.OpenXml) o
/// <c>.csv</c> (UTF-8 con BOM, separador <c>;</c> y decimales de la cultura actual, para que Excel en español lo abra bien con
/// doble clic). Con un solo FCA3100 las hojas y columnas son las de siempre (el otro programa del laboratorio las lee): solo
/// se añade «Gráficas» al final del Excel de resultados y la columna «Contador» al final de cada línea del CSV. Con
/// «Ambos» hay hojas por contador (sufijo « FCA» / « FPGA»), «Comparación contadores» y «Validación FPGA» (ADR 0012).
/// </summary>
public sealed class CalibrationFileExporter : ICalibrationExporter
{
    /// <summary>Separador de campos del CSV.</summary>
    public const char CsvSeparator = ';';

    /// <summary>Nombre de la hoja de gráficas.</summary>
    public const string ChartsSheet = "Gráficas";

    /// <summary>Nombre de la hoja de comparación entre contadores (solo con «Ambos»).</summary>
    public const string ComparisonSheet = "Comparación contadores";

    /// <summary>Nombre de la hoja de validación del FPGA frente al FCA3100 (solo con «Ambos»; información secundaria).</summary>
    public const string ValidationSheet = "Validación FPGA";

    /// <summary>Factor de L/min a m³/h (Qn de la gráfica «Error vs Qn» de la planilla).</summary>
    public const double LitersPerMinuteToCubicMetersPerHour = 0.06;

    private const string SummarySheet = "Resumen";
    private const string NumberFormat = "0.000000";
    private const string Title = "Electrónica Lab · Calibración de caudalímetro";
    private const string PulsesNote = "La diferencia de pulsos incluye el efecto de la diferencia de arranque (frecuencia × diferencia) y del cierre de la compuerta del FCA3100 por el PC (decenas de ms); la comparación justa del FPGA es la de frecuencia (ppm).";
    private const int ChartsTableFirstRow = 3;
    private const int ChartWidthColumns = 9;
    private const int ChartHeightRows = 20;
    private const int ChartGapRows = 2;

    /// <inheritdoc />
    public Task ExportSeriesAsync(
        CalibrationDocument calibration,
        ExportHeader header,
        IReadOnlyList<CounterExportInfo> counters,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(counters);
        string fullPath = NormalizePath(path);
        string extension = Path.GetExtension(fullPath);
        if (string.Equals(extension, ICalibrationExporter.CsvExtension, StringComparison.OrdinalIgnoreCase))
        {
            return WriteCsvAsync(calibration, header, counters, fullPath, cancellationToken);
        }

        if (string.Equals(extension, ICalibrationExporter.ExcelExtension, StringComparison.OrdinalIgnoreCase))
        {
            return Task.Run(
                () =>
                {
                    using var workbook = new XLWorkbook();
                    AddMeasurementSummarySheet(workbook, calibration, header, counters);
                    for (int index = 0; index < calibration.Points.Count; index++)
                    {
                        foreach (CounterKind counter in calibration.SelectedCounters)
                        {
                            AddMeasurementsSheet(workbook, calibration, index, counter);
                        }
                    }

                    if (calibration.Counters == CounterSelection.Both)
                    {
                        AddComparisonSheet(workbook, CounterComparison.Build(calibration, []), withResults: false);
                    }

                    workbook.SaveAs(fullPath);
                },
                cancellationToken);
        }

        throw new NotSupportedException("Elige un archivo .xlsx (Excel) o .csv.");
    }

    /// <inheritdoc />
    public Task ExportResultsAsync(CalibrationResultsExport results, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        string fullPath = NormalizePath(path);
        if (!string.Equals(Path.GetExtension(fullPath), ICalibrationExporter.ExcelExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Los resultados se exportan a Excel (.xlsx).");
        }

        return Task.Run(() => File.WriteAllBytes(fullPath, BuildResultsWorkbook(results)), cancellationToken);
    }

    /// <summary>Nombre de la hoja de mediciones de un punto.</summary>
    /// <param name="number">Número del punto.</param>
    /// <param name="suffix">Sufijo del contador (« FCA» / « FPGA» con «Ambos»; vacío con uno).</param>
    /// <returns>«Punto k» o «Punto k FPGA».</returns>
    internal static string MeasurementsSheetName(int number, string suffix = "") => string.Create(CultureInfo.InvariantCulture, $"Punto {number}{suffix}");

    /// <summary>Nombre de la hoja de MF y error de un punto.</summary>
    /// <param name="number">Número del punto.</param>
    /// <param name="suffix">Sufijo del contador.</param>
    /// <returns>«MF y error Pk».</returns>
    internal static string ResultsSheetName(int number, string suffix = "") => string.Create(CultureInfo.InvariantCulture, $"MF y error P{number}{suffix}");

    /// <summary>Nombre de la hoja de incertidumbre de un punto.</summary>
    /// <param name="number">Número del punto.</param>
    /// <param name="suffix">Sufijo del contador.</param>
    /// <returns>«Incertidumbre Pk».</returns>
    internal static string UncertaintySheetName(int number, string suffix = "") => string.Create(CultureInfo.InvariantCulture, $"Incertidumbre P{number}{suffix}");

    /// <summary>Formatea un valor para el CSV con la cultura actual (sin separador de miles).</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Texto del campo, entrecomillado si hace falta.</returns>
    internal static string FormatCsvField(object? value)
    {
        string text = value switch
        {
            null => string.Empty,
            double number when double.IsFinite(number) => number.ToString("0.#########", CultureInfo.CurrentCulture),
            double => string.Empty,
            long integer => integer.ToString(CultureInfo.CurrentCulture),
            _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty,
        };

        // Evita la inyección de fórmulas al abrir el CSV en Excel (texto que empieza por =, +, -, @, tabulador o retorno de
        // carro; OWASP «CSV Injection», CWE-1236, QA3-009). Solo afecta a textos: los números y las columnas no cambian.
        if (value is string && text.Length > 0 && text[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            text = "'" + text;
        }

        bool needsQuotes = text.Contains(CsvSeparator, StringComparison.Ordinal) || text.Contains('"', StringComparison.Ordinal)
            || text.Contains('\n', StringComparison.Ordinal) || text.Contains('\r', StringComparison.Ordinal);
        return needsQuotes ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    /// <summary>Libro de resultados completo (hojas de ClosedXML + gráficas nativas), en memoria.</summary>
    /// <param name="results">Datos de la exportación.</param>
    /// <returns>Contenido del .xlsx.</returns>
    internal static byte[] BuildResultsWorkbook(CalibrationResultsExport results)
    {
        CalibrationDocument calibration = results.Calibration;
        IReadOnlyList<ScatterChartSpec> charts;
        using var stream = new MemoryStream();
        using (var workbook = new XLWorkbook())
        {
            AddResultsSummarySheet(workbook, results);
            for (int index = 0; index < calibration.Points.Count; index++)
            {
                foreach (CounterKind counter in calibration.SelectedCounters)
                {
                    string suffix = SeriesTableLayout.SheetSuffix(calibration, counter);
                    AddMeasurementsSheet(workbook, calibration, index, counter);
                    if (PointOf(results, counter, index) is { Outcome: { } outcome } point)
                    {
                        AddResultsSheet(workbook, index + 1, suffix, point.Series, outcome);
                        AddUncertaintySheet(workbook, index + 1, suffix, point.Inputs, outcome);
                    }
                }
            }

            CounterComparisonReport? comparison = calibration.Counters == CounterSelection.Both
                ? results.Comparison ?? CounterComparison.Build(calibration, results.Calculations)
                : null;
            if (comparison is not null)
            {
                AddComparisonSheet(workbook, comparison, withResults: true);
            }

            charts = AddChartsSheet(workbook, results);
            if (comparison is not null)
            {
                AddValidationSheet(workbook, comparison.Validation);
            }

            workbook.SaveAs(stream);
        }

        ExcelScatterChartWriter.AddCharts(stream, ChartsSheet, charts);
        return stream.ToArray();
    }

    private static PointCalculation? PointOf(CalibrationResultsExport results, CounterKind counter, int index) =>
        results.Calculations.FirstOrDefault(calculation => calculation.Counter == counter) is { } calculation && index < calculation.Points.Count
            ? calculation.Points[index]
            : null;

    private static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path);
    }

    private static async Task WriteCsvAsync(CalibrationDocument calibration, ExportHeader header, IReadOnlyList<CounterExportInfo> counters, string path, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        AppendCsvLine(builder, [Title]);
        foreach ((string key, object? value) in SeriesTableLayout.DocumentHeader(calibration, header, counters))
        {
            AppendCsvLine(builder, [key, value]);
        }

        CounterKind first = calibration.SelectedCounters[0];
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            string prefix = string.Create(CultureInfo.CurrentCulture, $"Punto {index + 1} · ");
            foreach ((string key, object? value) in SeriesTableLayout.PointHeader(calibration, index, first).Skip(1))
            {
                if (key != SeriesTableLayout.CounterColumn)
                {
                    AppendCsvLine(builder, [prefix + key, value]);
                }
            }
        }

        builder.AppendLine();
        AppendCsvLine(builder, [SeriesTableLayout.PointColumn, .. SeriesTableLayout.Headers(calibration.Settings.Method), SeriesTableLayout.CounterColumn]);
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            // Con «Ambos», primero todas las filas del FCA3100 del punto y después las del FPGA.
            foreach (CounterKind counter in calibration.SelectedCounters)
            {
                foreach (SeriesRow row in calibration.PointSeries(index, counter).Rows)
                {
                    AppendCsvLine(builder, [(long)(index + 1), .. SeriesTableLayout.Values(row), SeriesTableLayout.CounterCode(counter)]);
                }
            }
        }

        // Trazabilidad del FPGA al final del archivo: la cabecera y la tabla empiezan en la misma línea que en la v3.0.
        IReadOnlyList<(string Key, object? Value)> fpgaTrace = SeriesTableLayout.FpgaTraceHeader(calibration, counters);
        if (fpgaTrace.Count > 0)
        {
            builder.AppendLine();
            foreach ((string key, object? value) in fpgaTrace)
            {
                AppendCsvLine(builder, [key, value]);
            }
        }

        await File.WriteAllTextAsync(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken).ConfigureAwait(false);
    }

    private static void AppendCsvLine(StringBuilder builder, IEnumerable<object?> values) =>
        builder.AppendJoin(CsvSeparator, values.Select(FormatCsvField)).Append("\r\n");

    private static void AddMeasurementSummarySheet(XLWorkbook workbook, CalibrationDocument calibration, ExportHeader header, IReadOnlyList<CounterExportInfo> counters)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(SummarySheet);
        int row = WriteTitleAndPairs(sheet, SeriesTableLayout.SummaryHeader(calibration, header, counters));
        WriteSection(sheet, ref row, "Mediciones por punto de caudal");
        WriteTable(
            sheet,
            ref row,
            SeriesTableLayout.MeasurementSummaryHeaders(calibration),
            Enumerable.Range(0, calibration.Points.Count)
                .SelectMany(index => calibration.SelectedCounters.Select(counter => SeriesTableLayout.MeasurementSummaryValues(calibration, index, counter))));
        sheet.Columns().AdjustToContents();
    }

    private static void AddMeasurementsSheet(XLWorkbook workbook, CalibrationDocument calibration, int index, CounterKind counter)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(MeasurementsSheetName(index + 1, SeriesTableLayout.SheetSuffix(calibration, counter)));
        int row = WriteTitleAndPairs(sheet, SeriesTableLayout.PointHeader(calibration, index, counter));
        row++;
        bool trace = SeriesTableLayout.HasCounterTrace(calibration);
        List<string> headers = [.. SeriesTableLayout.Headers(calibration.Settings.Method)];
        if (trace)
        {
            headers.AddRange(SeriesTableLayout.CounterTraceHeaders);
        }

        WriteHeaderRow(sheet, row, headers);
        int firstDataRow = row + 1;
        foreach (PointRow pointRow in calibration.Points[index].Rows)
        {
            row++;
            List<object?> values = [.. SeriesTableLayout.Values(pointRow.ToSeriesRow(counter))];
            if (trace)
            {
                values.AddRange(SeriesTableLayout.CounterTraceValues(pointRow, counter));
            }

            for (int column = 0; column < values.Count; column++)
            {
                SetCell(sheet.Cell(row, column + 1), values[column]);
            }
        }

        sheet.SheetView.FreezeRows(firstDataRow - 1);
        sheet.Columns().AdjustToContents();
    }

    private static int WriteTitleAndPairs(IXLWorksheet sheet, IEnumerable<(string Key, object? Value)> pairs)
    {
        sheet.Cell(1, 1).Value = Title;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 13;
        int row = 1;
        foreach ((string key, object? value) in pairs)
        {
            row++;
            sheet.Cell(row, 1).Value = key;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            SetCell(sheet.Cell(row, 2), value);
        }

        return row + 1;
    }

    private static void AddResultsSummarySheet(XLWorkbook workbook, CalibrationResultsExport results)
    {
        CalibrationDocument calibration = results.Calibration;
        CalibrationInputs inputs = results.Inputs;
        bool several = calibration.SelectedCounters.Count > 1;
        IXLWorksheet sheet = workbook.Worksheets.Add(SummarySheet);
        int row = WriteTitleAndPairs(sheet, SeriesTableLayout.SummaryHeader(calibration, results.Header, results.Counters));
        WriteSection(sheet, ref row, "Datos comunes del cálculo");
        WritePairs(sheet, ref row,
        [
            ("Patrón", inputs.StandardCode),
            ("Temperatura de referencia [°C]", inputs.ReferenceTemperatureCelsius),
            ("Factor de cobertura k", inputs.CoverageFactor),
            ("Piso de CMC", inputs.ApplyUncertaintyFloor ? "Sí" : "No"),
        ]);

        List<string> headers = [SeriesTableLayout.PointColumn];
        if (several)
        {
            headers.Add(SeriesTableLayout.CounterColumn);
        }

        headers.AddRange(["Etiqueta", "Filas", "Caudal IBP [L/min]", "MF", "U(MF)", "Error [%]", "U(E) [puntos %]", "KF corregido [pulsos/L]", "U(KF) [pulsos/L]", "U relativa informada [%]", "Estado"]);
        WriteSection(sheet, ref row, "Resultados por punto de caudal (Error = (1 − MF)·100; U con el factor k)");
        WriteTable(
            sheet,
            ref row,
            headers,
            Enumerable.Range(0, calibration.Points.Count).SelectMany(index => results.Calculations
                .Where(calculation => index < calculation.Points.Count)
                .Select(calculation => ResultsSummaryValues(calculation.Points[index], several ? SeriesTableLayout.CounterCode(calculation.Counter) : null))));
        sheet.Columns().AdjustToContents();
    }

    private static List<object?> ResultsSummaryValues(PointCalculation point, string? counter)
    {
        List<object?> values = [(long)point.Number];
        if (counter is not null)
        {
            values.Add(counter);
        }

        if (point.Outcome is { IsValid: true } outcome)
        {
            values.AddRange(
            [
                point.Label, (long)outcome.Rows.Count, outcome.Point.Caudal, outcome.MeterFactor, outcome.MeterFactorUncertainty,
                outcome.ErrorPercent, outcome.ErrorUncertaintyPercentPoints, outcome.CorrectedKFactor, outcome.CorrectedKFactorUncertainty,
                outcome.ReportedUncertaintyPercent, "Calculado",
            ]);
        }
        else
        {
            values.AddRange([point.Label, null, null, null, null, null, null, null, null, null, point.ErrorMessage ?? MultiPointCalculation.EngineFailedMessage]);
        }

        return values;
    }

    private static void AddComparisonSheet(XLWorkbook workbook, CounterComparisonReport comparison, bool withResults)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(ComparisonSheet);
        sheet.Cell(1, 1).Value = Title;
        sheet.Cell(1, 1).Style.Font.Bold = true;
        sheet.Cell(1, 1).Style.Font.FontSize = 13;
        int row = 3;
        if (withResults)
        {
            WriteSection(sheet, ref row, "Resultados por punto (FPGA − FCA3100)");
            WriteTable(
                sheet,
                ref row,
                [SeriesTableLayout.PointColumn, "MF FCA3100", "MF FPGA", "Diferencia MF", "Error FCA3100 [%]", "Error FPGA [%]", "Diferencia de error [puntos %]", "Filas simultáneas", "Filas no simultáneas"],
                comparison.Points.Select(point => (IReadOnlyList<object?>)
                [
                    (long)point.PointNumber, point.MeterFactorFca, point.MeterFactorFpga, Difference(point.MeterFactorFca, point.MeterFactorFpga),
                    point.ErrorPercentFca, point.ErrorPercentFpga, Difference(point.ErrorPercentFca, point.ErrorPercentFpga),
                    (long)point.Rows.Count, (long)point.NonSimultaneousRows,
                ]));
        }

        WriteSection(sheet, ref row, "Diferencias por fila (solo filas medidas a la vez con los dos contadores)");
        WriteTable(
            sheet,
            ref row,
            [
                SeriesTableLayout.PointColumn, "Fila", "Pulsos patrón FCA3100", "Pulsos patrón FPGA", "Diferencia pulsos patrón", "Diferencia patrón [%]",
                "Pulsos IBP FCA3100", "Pulsos IBP FPGA", "Diferencia pulsos IBP", "Diferencia IBP [%]", "Frecuencia patrón FPGA − FCA3100 [ppm]",
                "Frecuencia IBP FPGA − FCA3100 [ppm]", "Tiempo FCA3100 [s]", "Tiempo FPGA corregido [s]", "Diferencia de arranque [ms]",
            ],
            comparison.Points.SelectMany(point => point.Rows).Select(difference => (IReadOnlyList<object?>)
            [
                (long)difference.PointNumber, (long)difference.RowNumber, difference.ReferencePulsesFca, difference.ReferencePulsesFpga,
                difference.ReferencePulsesDifference, difference.ReferencePulsesDifferencePercent, difference.UnderTestPulsesFca,
                difference.UnderTestPulsesFpga, difference.UnderTestPulsesDifference, difference.UnderTestPulsesDifferencePercent,
                difference.ReferenceFrequencyPpm, difference.UnderTestFrequencyPpm, difference.GateSecondsFca, difference.GateSecondsFpga,
                difference.StartSkewMilliseconds,
            ]));
        int excluded = comparison.Points.Sum(point => point.NonSimultaneousRows);
        if (excluded > 0)
        {
            sheet.Cell(row, 1).Value = string.Create(
                CultureInfo.CurrentCulture,
                $"{excluded} fila(s) no simultánea(s) (una lectura se repitió sola o falta) no se comparan.");
            row++;
        }

        sheet.Cell(row, 1).Value = PulsesNote;
        sheet.Columns().AdjustToContents();
        sheet.Column(1).Width = Math.Min(sheet.Column(1).Width, 40);
    }

    private static void AddValidationSheet(XLWorkbook workbook, CounterValidationSummary validation)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(ValidationSheet);
        sheet.Cell(1, 1).Value = "Validación del contador FPGA frente al FCA3100 (información secundaria)";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        int row = 3;
        WriteTable(
            sheet,
            ref row,
            ["Magnitud", "Filas", "Media", "Desviación estándar"],
            [
                StatisticRow("Frecuencia patrón FPGA − FCA3100 [ppm]", validation.ReferenceFrequencyPpm),
                StatisticRow("Frecuencia IBP FPGA − FCA3100 [ppm]", validation.UnderTestFrequencyPpm),
                StatisticRow("Diferencia de pulsos del patrón [%]", validation.ReferencePulsesPercent),
                StatisticRow("Diferencia de pulsos del IBP [%]", validation.UnderTestPulsesPercent),
                StatisticRow("Diferencia de arranque [ms]", validation.StartSkewMilliseconds),
            ]);
        WritePairs(sheet, ref row,
        [
            ("Tolerancia [ppm]", validation.TolerancePpm),
            ("¿Cumple? (|media de frecuencia| ≤ tolerancia en patrón e IBP)", validation.WithinTolerance switch { true => "Cumple", false => "No cumple", _ => "Sin datos" }),
            ("Corrección sugerida para el FPGA [ppm]", validation.SuggestedCorrectionPpm),
        ]);
        sheet.Cell(row, 1).Value = "La corrección sugerida es orientativa: si la quieres usar, escríbela a mano en «Conexión contador FPGA» y vuelve a medir. No se aplica sola.";
        sheet.Cell(row + 1, 1).Value = PulsesNote;
        sheet.Columns().AdjustToContents();
        sheet.Column(1).Width = Math.Min(sheet.Column(1).Width, 60);
    }

    private static IReadOnlyList<object?> StatisticRow(string name, ValidationStatistic statistic) =>
        [name, (long)statistic.Count, statistic.Mean, statistic.StandardDeviation];

    private static double? Difference(double? fca, double? fpga) => fca is { } a && fpga is { } b ? b - a : null;

    /// <summary>
    /// Hoja «Gráficas»: arriba la tabla de datos (una fila por punto calculado, agrupada por contador y ordenada por caudal)
    /// y debajo las tres gráficas de la planilla. Devuelve las gráficas para añadirlas después de guardar con ClosedXML.
    /// </summary>
    private static IReadOnlyList<ScatterChartSpec> AddChartsSheet(XLWorkbook workbook, CalibrationResultsExport results)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(ChartsSheet);
        sheet.Cell(1, 1).Value = "Datos de las gráficas (caudal = caudal del IBP del punto; las barras son ±U)";
        sheet.Cell(1, 1).Style.Font.Bold = true;
        string[] headers = [SeriesTableLayout.PointColumn, SeriesTableLayout.CounterColumn, "Caudal Q [L/min]", "Qn [m³/h]", "MF", "U(MF)", "Error E [%]", "U(E) [puntos %]"];
        WriteHeaderRow(sheet, ChartsTableFirstRow - 1, headers);
        int row = ChartsTableFirstRow;
        var groups = new List<(CounterKind Counter, int First, int Last, List<CalibrationOutcome> Outcomes)>();
        foreach (CounterCalculation calculation in results.Calculations)
        {
            List<(int Number, CalibrationOutcome Outcome)> valid = calculation.Points
                .Where(point => point.Outcome is { IsValid: true })
                .Select(point => (point.Number, point.Outcome!))
                .OrderBy(point => point.Item2.Point.Caudal)
                .ToList();
            if (valid.Count == 0)
            {
                continue;
            }

            int first = row;
            foreach ((int number, CalibrationOutcome outcome) in valid)
            {
                object?[] values =
                [
                    (long)number, SeriesTableLayout.CounterCode(calculation.Counter), outcome.Point.Caudal, outcome.Point.Caudal * LitersPerMinuteToCubicMetersPerHour,
                    outcome.MeterFactor, outcome.MeterFactorUncertainty, outcome.ErrorPercent, outcome.ErrorUncertaintyPercentPoints,
                ];
                for (int column = 0; column < values.Length; column++)
                {
                    SetCell(sheet.Cell(row, column + 1), values[column]);
                }

                row++;
            }

            groups.Add((calculation.Counter, first, row - 1, valid.Select(point => point.Outcome).ToList()));
        }

        sheet.Columns().AdjustToContents();
        if (groups.Count == 0)
        {
            sheet.Cell(row + 1, 1).Value = "No hay puntos calculados: no se dibujan gráficas.";
            return [];
        }

        int chartTop = row + 1;
        ScatterChartSpec Chart(string title, string xTitle, string yTitle, char xColumn, char yColumn, char errorColumn, Func<CalibrationOutcome, double> x, Func<CalibrationOutcome, double> y, Func<CalibrationOutcome, double> error, bool trendline, int order)
        {
            int top = chartTop + (order * (ChartHeightRows + ChartGapRows));
            List<ScatterSeriesSpec> series = groups.Select(group => new ScatterSeriesSpec(
                CalibrationDocument.CounterName(group.Counter),
                Range(xColumn, group.First, group.Last),
                Range(yColumn, group.First, group.Last),
                group.Outcomes.Select(x).ToList(),
                group.Outcomes.Select(y).ToList(),
                Range(errorColumn, group.First, group.Last),
                group.Outcomes.Select(error).ToList(),
                trendline)).ToList();
            return new ScatterChartSpec(title, xTitle, yTitle, series, 0, top, ChartWidthColumns, top + ChartHeightRows);
        }

        return
        [
            Chart("Error relativo vs caudal volumétrico", "Caudal Q [L/min]", "Error E [%]", 'C', 'G', 'H',
                outcome => outcome.Point.Caudal, outcome => outcome.ErrorPercent, outcome => outcome.ErrorUncertaintyPercentPoints, trendline: false, order: 0),
            Chart("Factor del medidor en función del caudal volumétrico", "Caudal Q [L/min]", "MF", 'C', 'E', 'F',
                outcome => outcome.Point.Caudal, outcome => outcome.MeterFactor, outcome => outcome.MeterFactorUncertainty, trendline: true, order: 1),
            Chart("Relación de error en función del caudal", "Qn [m³/h]", "Error E [%]", 'D', 'G', 'H',
                outcome => outcome.Point.Caudal * LitersPerMinuteToCubicMetersPerHour, outcome => outcome.ErrorPercent, outcome => outcome.ErrorUncertaintyPercentPoints, trendline: false, order: 2),
        ];
    }

    private static string Range(char column, int first, int last) => string.Create(CultureInfo.InvariantCulture, $"${column}${first}:${column}${last}");

    private static void WriteHeaderRow(IXLWorksheet sheet, int row, IReadOnlyList<string> headers)
    {
        for (int column = 0; column < headers.Count; column++)
        {
            sheet.Cell(row, column + 1).Value = headers[column];
        }

        IXLRange range = sheet.Range(row, 1, row, headers.Count);
        range.Style.Font.Bold = true;
        range.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
        range.Style.Alignment.WrapText = true;
    }

    private static void SetCell(IXLCell cell, object? value)
    {
        switch (value)
        {
            case null:
                cell.Value = Blank.Value;
                break;
            case double number when double.IsFinite(number):
                cell.Value = number;
                cell.Style.NumberFormat.Format = NumberFormat;
                break;
            case double:
                cell.Value = Blank.Value;
                break;
            case long integer:
                cell.Value = integer;
                break;
            case int integer:
                cell.Value = integer;
                break;
            default:
                cell.Value = Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty;
                break;
        }
    }

    private static void WriteTable(IXLWorksheet sheet, ref int row, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object?>> rows)
    {
        WriteHeaderRow(sheet, row, headers);
        foreach (IReadOnlyList<object?> values in rows)
        {
            row++;
            for (int column = 0; column < values.Count; column++)
            {
                SetCell(sheet.Cell(row, column + 1), values[column]);
            }
        }

        row += 2;
    }

    private static void WriteSection(IXLWorksheet sheet, ref int row, string title)
    {
        sheet.Cell(row, 1).Value = title;
        sheet.Cell(row, 1).Style.Font.Bold = true;
        sheet.Cell(row, 1).Style.Font.FontSize = 12;
        row++;
    }

    private static void WritePairs(IXLWorksheet sheet, ref int row, IEnumerable<(string Key, object? Value)> pairs)
    {
        foreach ((string key, object? value) in pairs)
        {
            sheet.Cell(row, 1).Value = key;
            sheet.Cell(row, 1).Style.Font.Bold = true;
            SetCell(sheet.Cell(row, 2), value);
            row++;
        }

        row++;
    }

    private static void AddResultsSheet(XLWorkbook workbook, int number, string suffix, SeriesDocument series, CalibrationOutcome outcome)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(ResultsSheetName(number, suffix));
        int row = 1;
        WriteSection(sheet, ref row, "Resultados por fila (Error = (1 − MF)·100)");
        string flowUnit = SeriesUnits.ReferenceFlow(series.Settings.Method);
        WriteTable(
            sheet,
            ref row,
            [$"N.º", $"Caudal patrón [{flowUnit}]", "CTL patrón", "CTL IBP", "CPL patrón", "CPL IBP", "Volumen corregido patrón [L]", "Volumen corregido IBP [L]", "MF", "KF corregido [pulsos/L]", "Error [%]"],
            outcome.Rows.Select(result => (IReadOnlyList<object?>)
            [
                (long)result.Number, result.ReferenceFlow, result.CtlReference, result.CtlUnderTest, result.CplReference, result.CplUnderTest,
                result.CorrectedReferenceVolume, result.CorrectedUnderTestVolume, result.MeterFactor, result.CorrectedKFactor, result.ErrorPercent,
            ]));

        WriteSection(sheet, ref row, "Resumen de las filas");
        SeriesStatistics stats = outcome.Statistics;
        WriteTable(
            sheet,
            ref row,
            ["Magnitud", "Media", "Desviación estándar"],
            [
                ["MF", stats.MeanMeterFactor, stats.StdMeterFactor],
                ["Error [%]", stats.MeanErrorPercent, stats.StdErrorPercent],
                ["KF corregido [pulsos/L]", stats.MeanCorrectedKFactor, stats.StdCorrectedKFactor],
            ]);

        WriteSection(sheet, ref row, "Resultado del punto (con los promedios, como la planilla)");
        WritePairs(sheet, ref row,
        [
            // El motor informa el caudal del punto con los pulsos del IBP: (Nm/KFm)/t·60, siempre en L/min.
            ("Caudal IBP [L/min]", outcome.Point.Caudal),
            ("MF", outcome.MeterFactor),
            ("KF corregido [pulsos/L]", outcome.CorrectedKFactor),
            ("Error [%]", outcome.ErrorPercent),
            ("Densidad del patrón usada [kg/m³]", outcome.StandardDensityUsed),
            ("Densidad del agua a la T. de referencia [kg/m³]", outcome.Service.DensidadReferencia),
        ]);
        sheet.Columns().AdjustToContents();
    }

    private static void AddUncertaintySheet(XLWorkbook workbook, int number, string suffix, CalibrationInputs inputs, CalibrationOutcome outcome)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(UncertaintySheetName(number, suffix));
        int row = 1;
        WriteSection(sheet, ref row, "Datos del cálculo");
        WritePairs(sheet, ref row,
        [
            ("Patrón", inputs.StandardCode),
            ("Sensor de temperatura del patrón", inputs.ReferenceTemperatureSensorCode),
            ("Sensor de temperatura del IBP", inputs.UnderTestTemperatureSensorCode),
            ("Sensor de presión del patrón", inputs.ReferencePressureSensorCode),
            ("Sensor de presión del IBP", inputs.UnderTestPressureSensorCode),
            ("Temperatura de referencia [°C]", inputs.ReferenceTemperatureCelsius),
            ("Ambiente inicial del punto (T [°C] / HR [%] / P [hPa])", SeriesTableLayout.DescribeAmbient(inputs.AmbientInitial)),
            ("Ambiente final del punto (T [°C] / HR [%] / P [hPa])", SeriesTableLayout.DescribeAmbient(inputs.AmbientFinal)),
            ("Fecha de calibración", inputs.CalibrationDate.ToString("dd/MM/yyyy", CultureInfo.CurrentCulture)),
        ]);

        Presupuesto budget = outcome.Point.Presupuesto;
        WriteSection(sheet, ref row, "Presupuesto de incertidumbre de MF");
        WriteTable(
            sheet,
            ref row,
            ["Fuente", "Unidad", "Origen", "Valor", "Incertidumbre declarada", "Tipo", "Distribución", "u(xi)", "Coeficiente ci", "Contribución ci·u(xi)", "Aporte [%]", "En la suma"],
            budget.Fuentes.Select(source => (IReadOnlyList<object?>)
            [
                source.Nombre, source.Unidad, source.Origen, source.Valor, source.IncertidumbreOriginal, source.Tipo.ToString(),
                source.Distribucion.ToString(), source.IncertidumbreTipica, source.Ci, source.Contribucion, source.AportePorcentual,
                source.IncluidaEnSuma ? "Sí" : "No",
            ]));

        WriteSection(sheet, ref row, "Resultado");
        WritePairs(sheet, ref row,
        [
            ("Incertidumbre combinada uc (MF)", budget.IncertidumbreCombinada),
            ("Factor de cobertura k", budget.FactorCobertura),
            ("Incertidumbre expandida U (MF)", budget.IncertidumbreExpandida),
            ("U relativa calculada [%]", budget.IncertidumbreRelativa),
            ("U relativa informada [%]", outcome.ReportedUncertaintyPercent),
            ("Piso de CMC aplicado", budget.PisoAplicado ? "Sí" : "No"),
            ("Grados de libertad efectivos", double.IsFinite(budget.GradosLibertadEfectivos) ? budget.GradosLibertadEfectivos : null),
            ("MF", outcome.MeterFactor),
            ("U(MF)", outcome.MeterFactorUncertainty),
            ("Error E [%]", outcome.ErrorPercent),
            ("U(E) [puntos %]", outcome.ErrorUncertaintyPercentPoints),
            ("Resultado", string.Create(CultureInfo.CurrentCulture, $"MF = {outcome.MeterFactor:0.00000} ± {outcome.MeterFactorUncertainty:0.00000}; E = {outcome.ErrorPercent:0.000} % ± {outcome.ErrorUncertaintyPercentPoints:0.000} % (k = {budget.FactorCobertura:0.##})")),
        ]);

        if (outcome.Warnings.Count > 0)
        {
            WriteSection(sheet, ref row, "Avisos");
            foreach (string warning in outcome.Warnings)
            {
                sheet.Cell(row, 1).Value = warning;
                row++;
            }
        }

        sheet.Columns().AdjustToContents();
    }
}
