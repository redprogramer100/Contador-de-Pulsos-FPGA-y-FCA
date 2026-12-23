using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Infrastructure.Series;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Exportación con uno o dos contadores (ADR 0012, plan §7): hojas en el orden acordado, CSV con «Contador» al final de cada
/// línea (sin mover columnas: el otro programa del laboratorio lee estos archivos) y hoja «Gráficas» con las tres gráficas
/// nativas de Excel de la planilla, una serie por contador y barras de error = U. Se abre el .xlsx generado con
/// DocumentFormat.OpenXml para comprobar las partes de gráfico y sus series.
/// </summary>
public sealed class TwoCountersExportTests : IDisposable
{
    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), "operador1", "Tektronix FCA3100 SIM00001", IsSimulated: true);
    private static readonly IReadOnlyList<CounterExportInfo> BothCounters =
    [
        new(CounterKind.Fca3100, "Tektronix FCA3100 SIM00001", true, null),
        new(CounterKind.Fpga, "ElectronicaLab ContadorFPGA SIM-FPGA", true, -16),
    ];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLabTests", Guid.NewGuid().ToString("N"));
    private readonly CalibrationFileExporter _exporter = new();
    private readonly BibliotecaInstrumentos _library = BibliotecaInstrumentos.PorDefecto();
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public TwoCountersExportTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        Directory.Delete(_directory, recursive: true);
    }

    // ---------- Resultados con un contador: lo de siempre + «Gráficas» al final ----------

    [Fact]
    public async Task Results_SingleCounter_SameSheetsAsBefore_PlusChartsAtTheEnd_WithThreeNativeCharts()
    {
        // Arrange
        CalibrationDocument calibration = SingleCounter(points: 3);
        string path = Path.Combine(_directory, "resultado.xlsx");

        // Act
        await _exporter.ExportResultsAsync(Results(calibration, []), path);

        // Assert: hojas
        using (var workbook = new XLWorkbook(path))
        {
            Assert.Equal(
                ["Resumen", "Punto 1", "MF y error P1", "Incertidumbre P1", "Punto 2", "MF y error P2", "Incertidumbre P2", "Punto 3", "MF y error P3", "Incertidumbre P3", "Gráficas"],
                workbook.Worksheets.Select(sheet => sheet.Name));
            IXLWorksheet charts = workbook.Worksheet("Gráficas");
            Assert.Equal("Caudal Q [L/min]", charts.Cell(2, 3).GetString());
            Assert.Equal("FCA3100", charts.Cell(3, 2).GetString());
            Assert.Equal(charts.Cell(3, 3).GetDouble() * CalibrationFileExporter.LitersPerMinuteToCubicMetersPerHour, charts.Cell(3, 4).GetDouble(), 9);
            Assert.True(charts.Cell(3, 3).GetDouble() < charts.Cell(4, 3).GetDouble(), "Ordenadas por caudal");
        }

        // Assert: gráficas nativas
        IReadOnlyList<ChartInfo> found = ReadCharts(path);
        Assert.Equal(3, found.Count);
        Assert.Equal(["Error relativo vs caudal volumétrico", "Factor del medidor en función del caudal volumétrico", "Relación de error en función del caudal"], found.Select(chart => chart.Title));
        Assert.All(found, chart =>
        {
            ChartSeriesInfo series = Assert.Single(chart.Series);
            Assert.Equal("FCA3100", series.Name);
            Assert.Equal(3, series.PointCount);
            Assert.True(series.HasErrorBars);
            Assert.StartsWith("'Gráficas'!$", series.YRange, StringComparison.Ordinal);
        });
        Assert.Equal("'Gráficas'!$C$3:$C$5", found[0].Series[0].XRange);
        Assert.Equal("'Gráficas'!$G$3:$G$5", found[0].Series[0].YRange);
        Assert.Equal("'Gráficas'!$E$3:$E$5", found[1].Series[0].YRange);
        Assert.True(found[1].Series[0].HasTrendline);
        Assert.Equal("'Gráficas'!$D$3:$D$5", found[2].Series[0].XRange);
        Assert.Equal(["Caudal Q [L/min]", "Error E [%]"], found[0].AxisTitles);
        Assert.Equal(["Qn [m³/h]", "Error E [%]"], found[2].AxisTitles);
    }

    [Fact]
    public async Task Results_ChartParts_AreValidOpenXml()
    {
        string path = Path.Combine(_directory, "valido.xlsx");

        await _exporter.ExportResultsAsync(Results(SeriesTestData.Both(points: 2, rows: 3), BothCounters), path);

        using SpreadsheetDocument document = SpreadsheetDocument.Open(path, false);
        var validator = new OpenXmlValidator(FileFormatVersions.Office2010);
        WorksheetPart chartsSheet = SheetPart(document, CalibrationFileExporter.ChartsSheet);
        Assert.NotNull(chartsSheet.DrawingsPart);
        List<ValidationErrorInfo> errors = [.. validator.Validate(chartsSheet.DrawingsPart!.WorksheetDrawing)];
        foreach (ChartPart chart in chartsSheet.DrawingsPart.ChartParts)
        {
            errors.AddRange(validator.Validate(chart.ChartSpace));
        }

        errors.AddRange(validator.Validate(chartsSheet.Worksheet));
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(error => $"{error.Path?.XPath}: {error.Description}")));
    }

    // ---------- Resultados con «Ambos» ----------

    [Fact]
    public async Task Results_Both_SheetsPerCounter_ComparisonChartsAndValidationLast_TwoSeriesPerChart()
    {
        // Arrange
        CalibrationDocument both = SeriesTestData.Both(points: 2, rows: 3);
        string path = Path.Combine(_directory, "ambos.xlsx");

        // Act
        await _exporter.ExportResultsAsync(Results(both, BothCounters), path);

        // Assert: hojas
        using (var workbook = new XLWorkbook(path))
        {
            Assert.Equal(
                [
                    "Resumen",
                    "Punto 1 FCA", "MF y error P1 FCA", "Incertidumbre P1 FCA", "Punto 1 FPGA", "MF y error P1 FPGA", "Incertidumbre P1 FPGA",
                    "Punto 2 FCA", "MF y error P2 FCA", "Incertidumbre P2 FCA", "Punto 2 FPGA", "MF y error P2 FPGA", "Incertidumbre P2 FPGA",
                    "Comparación contadores", "Gráficas", "Validación FPGA",
                ],
                workbook.Worksheets.Select(sheet => sheet.Name));
            IXLWorksheet summary = workbook.Worksheet("Resumen");
            Assert.Contains(summary.CellsUsed(), cell => cell.GetString() == "ElectronicaLab ContadorFPGA SIM-FPGA (simulador)" || cell.GetString().Contains("SIM-FPGA", StringComparison.Ordinal));
            Assert.Contains(summary.CellsUsed(), cell => cell.GetString() == "Corrección de base de tiempo del FPGA [ppm]");
            IXLWorksheet comparison = workbook.Worksheet("Comparación contadores");
            Assert.Contains(comparison.CellsUsed(), cell => cell.GetString() == "Frecuencia patrón FPGA − FCA3100 [ppm]");
            Assert.Contains(comparison.CellsUsed(), cell => cell.GetString() == "Diferencia MF");
            IXLWorksheet validation = workbook.Worksheet("Validación FPGA");
            Assert.Contains(validation.CellsUsed(), cell => cell.GetString() == "Corrección sugerida para el FPGA [ppm]");
            IXLWorksheet fpgaPoint = workbook.Worksheet("Punto 1 FPGA");
            Assert.Contains(fpgaPoint.CellsUsed(), cell => cell.GetString() == "Diferencia de arranque FPGA − FCA3100 [ms]");
        }

        // Assert: una serie por contador en cada gráfica.
        IReadOnlyList<ChartInfo> found = ReadCharts(path);
        Assert.Equal(3, found.Count);
        Assert.All(found, chart =>
        {
            Assert.Equal(["FCA3100", "Contador FPGA"], chart.Series.Select(series => series.Name));
            Assert.All(chart.Series, series =>
            {
                Assert.Equal(2, series.PointCount);
                Assert.True(series.HasErrorBars);
            });
        });
        Assert.Equal("'Gráficas'!$C$3:$C$4", found[0].Series[0].XRange);
        Assert.Equal("'Gráficas'!$C$5:$C$6", found[0].Series[1].XRange);
    }

    [Fact]
    public async Task Results_Both_TenPoints_SheetNamesFitExcelAndAreUnique()
    {
        string path = Path.Combine(_directory, "diez.xlsx");

        await _exporter.ExportResultsAsync(Results(SeriesTestData.Both(points: 10, rows: 2), BothCounters), path);

        using var workbook = new XLWorkbook(path);
        List<string> names = workbook.Worksheets.Select(sheet => sheet.Name).ToList();
        Assert.Equal(1 + (10 * 2 * 3) + 3, names.Count);
        Assert.All(names, name => Assert.True(name.Length <= 31, name));
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("Incertidumbre P10 FPGA", names[^4]);
    }

    // ---------- Mediciones (paso 1) ----------

    [Fact]
    public async Task Series_Both_Xlsx_HasSheetsPerCounterAndComparison_NoCharts()
    {
        string path = Path.Combine(_directory, "serie.xlsx");

        await _exporter.ExportSeriesAsync(SeriesTestData.Both(points: 2, rows: 2), Header, BothCounters, path);

        using var workbook = new XLWorkbook(path);
        Assert.Equal(["Resumen", "Punto 1 FCA", "Punto 1 FPGA", "Punto 2 FCA", "Punto 2 FPGA", "Comparación contadores"], workbook.Worksheets.Select(sheet => sheet.Name));
        Assert.Contains(workbook.Worksheet("Resumen").CellsUsed(), cell => cell.GetString() == "Contador");
    }

    [Fact]
    public async Task Series_SingleCounter_Xlsx_IsUnchanged_NoTraceColumns()
    {
        string path = Path.Combine(_directory, "uno.xlsx");

        await _exporter.ExportSeriesAsync(SingleCounter(points: 2), Header, [], path);

        using var workbook = new XLWorkbook(path);
        Assert.Equal(["Resumen", "Punto 1", "Punto 2"], workbook.Worksheets.Select(sheet => sheet.Name));
        Assert.DoesNotContain(workbook.Worksheet("Punto 1").CellsUsed(), cell => cell.GetString() == "Diferencia de arranque FPGA − FCA3100 [ms]");
        Assert.DoesNotContain(workbook.Worksheet("Resumen").CellsUsed(), cell => cell.GetString() == "Contador");
    }

    [Fact]
    public async Task Csv_SingleCounter_AddsContadorAtTheEndOfEachLine_WithoutMovingColumns()
    {
        // Arrange
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
        string path = Path.Combine(_directory, "uno.csv");

        // Act
        await _exporter.ExportSeriesAsync(SingleCounter(points: 2), Header, [], path);

        // Assert
        string[] lines = (await File.ReadAllTextAsync(path, Encoding.UTF8)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        string header = Assert.Single(lines, line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal));
        string[] columns = header.Split(';');
        Assert.Equal("Contador", columns[^1]);
        Assert.Equal(columns.Length - 1, Array.IndexOf(columns, "Contador"));
        Assert.True(Array.IndexOf(columns, "Tiempo de compuerta [s]") < columns.Length - 1);
        List<string> data = lines.Where(line => line.StartsWith("1;", StringComparison.Ordinal) || line.StartsWith("2;", StringComparison.Ordinal)).ToList();
        Assert.Equal(6, data.Count);
        Assert.All(data, line =>
        {
            Assert.EndsWith(";FCA3100", line, StringComparison.Ordinal);
            Assert.Equal(columns.Length, line.Split(';').Length);
        });
    }

    [Fact]
    public async Task Csv_Both_FcaRowsThenFpgaRowsOfEachPoint()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string path = Path.Combine(_directory, "ambos.csv");

        await _exporter.ExportSeriesAsync(SeriesTestData.Both(points: 2, rows: 2), Header, BothCounters, path);

        string[] lines = (await File.ReadAllTextAsync(path, Encoding.UTF8)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        List<string> counters = lines
            .Where(line => line.StartsWith("1;", StringComparison.Ordinal) || line.StartsWith("2;", StringComparison.Ordinal))
            .Select(line => line[(line.LastIndexOf(';') + 1)..])
            .ToList();
        Assert.Equal(["FCA3100", "FCA3100", "FPGA", "FPGA", "FCA3100", "FCA3100", "FPGA", "FPGA"], counters);
        Assert.Contains(lines, line => line.StartsWith("Contadores;", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Ayudas

    private CalibrationResultsExport Results(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters)
    {
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, calibration.Settings.Method, new DateTime(2026, 12, 1));
        IReadOnlyList<CounterCalculation> calculations = new CalibrationCalculator().CalculateAllCounters(calibration, inputs, _library);
        Assert.All(calculations.SelectMany(calculation => calculation.Points), point => Assert.True(point.IsValid, point.ErrorMessage));
        CounterComparisonReport? comparison = calibration.Counters == CounterSelection.Both ? CounterComparison.Build(calibration, calculations) : null;
        return new CalibrationResultsExport(calibration, Header, counters, inputs, calculations, comparison);
    }

    private static CalibrationDocument SingleCounter(int points) => new(
        SeriesTestData.Settings(rows: 3),
        Enumerable.Range(1, points)
            .Select(k => FlowPointDocument.FromSeriesRows(
                Enumerable.Range(1, 3).Select(n => SeriesTestData.CompletedRow(n, (30_000 * k) + (n * 7), (30_090 * k) + (n * 11))),
                true))
            .ToList());

    private static WorksheetPart SheetPart(SpreadsheetDocument document, string name)
    {
        WorkbookPart workbook = document.WorkbookPart!;
        S.Sheet sheet = workbook.Workbook.Descendants<S.Sheet>().Single(candidate => candidate.Name == name);
        return (WorksheetPart)workbook.GetPartById(sheet.Id!);
    }

    private static List<ChartInfo> ReadCharts(string path)
    {
        using SpreadsheetDocument document = SpreadsheetDocument.Open(path, false);
        WorksheetPart sheet = SheetPart(document, CalibrationFileExporter.ChartsSheet);
        Assert.NotNull(sheet.DrawingsPart);
        Assert.NotNull(sheet.Worksheet.Elements<S.Drawing>().SingleOrDefault());

        // Orden de las gráficas: el de sus anclajes en el dibujo (de arriba abajo).
        DrawingsPart drawings = sheet.DrawingsPart!;
        return drawings.WorksheetDrawing
            .Descendants<C.ChartReference>()
            .Select(reference => (ChartPart)drawings.GetPartById(reference.Id!))
            .Select(chart => new ChartInfo(
                string.Concat(chart.ChartSpace.Descendants<C.Title>().First().Descendants<DocumentFormat.OpenXml.Drawing.Text>().Select(text => text.Text)),
                chart.ChartSpace.Descendants<C.ValueAxis>()
                    .Select(axis => string.Concat(axis.Descendants<DocumentFormat.OpenXml.Drawing.Text>().Select(text => text.Text)))
                    .ToList(),
                chart.ChartSpace.Descendants<C.ScatterChartSeries>()
                    .Select(series => new ChartSeriesInfo(
                        string.Concat(series.SeriesText?.Descendants<C.NumericValue>().Select(value => value.Text) ?? []),
                        series.Descendants<C.XValues>().Single().Descendants<C.Formula>().Single().Text,
                        series.Descendants<C.YValues>().Single().Descendants<C.Formula>().Single().Text,
                        (int)(series.Descendants<C.YValues>().Single().Descendants<C.PointCount>().Single().Val?.Value ?? 0),
                        series.Descendants<C.ErrorBars>().Any(),
                        series.Descendants<C.Trendline>().Any()))
                    .ToList()))
            .ToList();
    }

    private sealed record ChartInfo(string Title, IReadOnlyList<string> AxisTitles, IReadOnlyList<ChartSeriesInfo> Series);

    private sealed record ChartSeriesInfo(string Name, string XRange, string YRange, int PointCount, bool HasErrorBars, bool HasTrendline);
}
