using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Calculo;

namespace ElectronicaLab.Infrastructure.Series;

/// <summary>
/// Exporta la serie a <c>.xlsx</c> (ClosedXML, licencia MIT) o <c>.csv</c> (UTF-8 con BOM, separador <c>;</c> y decimales
/// de la cultura actual, para que Excel en español lo abra bien con doble clic).
/// </summary>
public sealed class CalibrationFileExporter : ICalibrationExporter
{
    /// <summary>Separador de campos del CSV.</summary>
    public const char CsvSeparator = ';';

    private const string SummarySheet = "Resumen";
    private const string NumberFormat = "0.000000";
    private const string Title = "Electrónica Lab · Calibración de caudalímetro";

    /// <inheritdoc />
    public Task ExportSeriesAsync(CalibrationDocument calibration, ExportHeader header, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(header);
        string fullPath = NormalizePath(path);
        string extension = Path.GetExtension(fullPath);
        if (string.Equals(extension, ICalibrationExporter.CsvExtension, StringComparison.OrdinalIgnoreCase))
        {
            return WriteCsvAsync(calibration, header, fullPath, cancellationToken);
        }

        if (string.Equals(extension, ICalibrationExporter.ExcelExtension, StringComparison.OrdinalIgnoreCase))
        {
            return Task.Run(
                () =>
                {
                    using var workbook = new XLWorkbook();
                    AddMeasurementSummarySheet(workbook, calibration, header);
                    for (int index = 0; index < calibration.Points.Count; index++)
                    {
                        AddMeasurementsSheet(workbook, calibration, index);
                    }

                    workbook.SaveAs(fullPath);
                },
                cancellationToken);
        }

        throw new NotSupportedException("Elige un archivo .xlsx (Excel) o .csv.");
    }

    /// <inheritdoc />
    public Task ExportResultsAsync(
        CalibrationDocument calibration,
        ExportHeader header,
        CalibrationInputs inputs,
        IReadOnlyList<PointCalculation> points,
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(points);
        string fullPath = NormalizePath(path);
        if (!string.Equals(Path.GetExtension(fullPath), ICalibrationExporter.ExcelExtension, StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Los resultados se exportan a Excel (.xlsx).");
        }

        return Task.Run(
            () =>
            {
                using var workbook = new XLWorkbook();
                AddResultsSummarySheet(workbook, calibration, header, inputs, points);
                for (int index = 0; index < calibration.Points.Count; index++)
                {
                    AddMeasurementsSheet(workbook, calibration, index);
                    if (index < points.Count && points[index] is { Outcome: { } outcome } point)
                    {
                        AddResultsSheet(workbook, index + 1, point.Series, outcome);
                        AddUncertaintySheet(workbook, index + 1, point.Inputs, outcome);
                    }
                }

                workbook.SaveAs(fullPath);
            },
            cancellationToken);
    }

    /// <summary>Nombre de la hoja de mediciones de un punto.</summary>
    /// <param name="number">Número del punto.</param>
    /// <returns>«Punto k».</returns>
    internal static string MeasurementsSheetName(int number) => string.Create(CultureInfo.InvariantCulture, $"Punto {number}");

    /// <summary>Nombre de la hoja de MF y error de un punto.</summary>
    /// <param name="number">Número del punto.</param>
    /// <returns>«MF y error Pk».</returns>
    internal static string ResultsSheetName(int number) => string.Create(CultureInfo.InvariantCulture, $"MF y error P{number}");

    /// <summary>Nombre de la hoja de incertidumbre de un punto.</summary>
    /// <param name="number">Número del punto.</param>
    /// <returns>«Incertidumbre Pk».</returns>
    internal static string UncertaintySheetName(int number) => string.Create(CultureInfo.InvariantCulture, $"Incertidumbre P{number}");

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

    private static string NormalizePath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.GetFullPath(path);
    }

    private static async Task WriteCsvAsync(CalibrationDocument calibration, ExportHeader header, string path, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();
        AppendCsvLine(builder, [Title]);
        foreach ((string key, object? value) in SeriesTableLayout.DocumentHeader(calibration, header))
        {
            AppendCsvLine(builder, [key, value]);
        }

        for (int index = 0; index < calibration.Points.Count; index++)
        {
            string prefix = string.Create(CultureInfo.CurrentCulture, $"Punto {index + 1} · ");
            foreach ((string key, object? value) in SeriesTableLayout.PointHeader(calibration, index).Skip(1))
            {
                AppendCsvLine(builder, [prefix + key, value]);
            }
        }

        builder.AppendLine();
        AppendCsvLine(builder, [SeriesTableLayout.PointColumn, .. SeriesTableLayout.Headers(calibration.Settings.Method)]);
        for (int index = 0; index < calibration.Points.Count; index++)
        {
            foreach (SeriesRow row in calibration.Points[index].Rows)
            {
                AppendCsvLine(builder, [(long)(index + 1), .. SeriesTableLayout.Values(row)]);
            }
        }

        await File.WriteAllTextAsync(path, builder.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken).ConfigureAwait(false);
    }

    private static void AppendCsvLine(StringBuilder builder, IEnumerable<object?> values) =>
        builder.AppendJoin(CsvSeparator, values.Select(FormatCsvField)).Append("\r\n");

    private static void AddMeasurementSummarySheet(XLWorkbook workbook, CalibrationDocument calibration, ExportHeader header)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(SummarySheet);
        int row = WriteTitleAndPairs(sheet, SeriesTableLayout.DocumentHeader(calibration, header));
        WriteSection(sheet, ref row, "Mediciones por punto de caudal");
        WriteTable(
            sheet,
            ref row,
            SeriesTableLayout.MeasurementSummaryHeaders(calibration),
            Enumerable.Range(0, calibration.Points.Count).Select(index => SeriesTableLayout.MeasurementSummaryValues(calibration, index)));
        sheet.Columns().AdjustToContents();
    }

    private static void AddMeasurementsSheet(XLWorkbook workbook, CalibrationDocument calibration, int index)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(MeasurementsSheetName(index + 1));
        int row = WriteTitleAndPairs(sheet, SeriesTableLayout.PointHeader(calibration, index));
        row++;
        IReadOnlyList<string> headers = SeriesTableLayout.Headers(calibration.Settings.Method);
        WriteHeaderRow(sheet, row, headers);
        int firstDataRow = row + 1;
        foreach (SeriesRow seriesRow in calibration.Points[index].Rows)
        {
            row++;
            IReadOnlyList<object?> values = SeriesTableLayout.Values(seriesRow);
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

    private static void AddResultsSummarySheet(XLWorkbook workbook, CalibrationDocument calibration, ExportHeader header, CalibrationInputs inputs, IReadOnlyList<PointCalculation> points)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(SummarySheet);
        int row = WriteTitleAndPairs(sheet, SeriesTableLayout.DocumentHeader(calibration, header));
        WriteSection(sheet, ref row, "Datos comunes del cálculo");
        WritePairs(sheet, ref row,
        [
            ("Patrón", inputs.StandardCode),
            ("Temperatura de referencia [°C]", inputs.ReferenceTemperatureCelsius),
            ("Factor de cobertura k", inputs.CoverageFactor),
            ("Piso de CMC", inputs.ApplyUncertaintyFloor ? "Sí" : "No"),
        ]);

        WriteSection(sheet, ref row, "Resultados por punto de caudal (Error = (1 − MF)·100; U con el factor k)");
        WriteTable(
            sheet,
            ref row,
            [SeriesTableLayout.PointColumn, "Etiqueta", "Filas", "Caudal IBP [L/min]", "MF", "U(MF)", "Error [%]", "U(E) [puntos %]", "KF corregido [pulsos/L]", "U(KF) [pulsos/L]", "U relativa informada [%]", "Estado"],
            points.Select(ResultsSummaryValues));
        sheet.Columns().AdjustToContents();
    }

    private static IReadOnlyList<object?> ResultsSummaryValues(PointCalculation point) => point.Outcome is { IsValid: true } outcome
        ?
        [
            (long)point.Number, point.Label, (long)outcome.Rows.Count, outcome.Point.Caudal, outcome.MeterFactor, outcome.MeterFactorUncertainty,
            outcome.ErrorPercent, outcome.ErrorUncertaintyPercentPoints, outcome.CorrectedKFactor, outcome.CorrectedKFactorUncertainty,
            outcome.ReportedUncertaintyPercent, "Calculado",
        ]
        : [(long)point.Number, point.Label, null, null, null, null, null, null, null, null, null, point.ErrorMessage ?? MultiPointCalculation.EngineFailedMessage];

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

    private static void AddResultsSheet(XLWorkbook workbook, int number, SeriesDocument series, CalibrationOutcome outcome)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(ResultsSheetName(number));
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

    private static void AddUncertaintySheet(XLWorkbook workbook, int number, CalibrationInputs inputs, CalibrationOutcome outcome)
    {
        IXLWorksheet sheet = workbook.Worksheets.Add(UncertaintySheetName(number));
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
