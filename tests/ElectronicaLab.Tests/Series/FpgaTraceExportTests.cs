using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using S = DocumentFormat.OpenXml.Spreadsheet;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Trazabilidad del FPGA (filtro de ruido en ns, entrada y ppm de cada canal) en el borrador y en los metadatos del Excel y
/// del CSV. En el CSV las 4 líneas del FPGA van al FINAL del archivo: la cabecera y la tabla empiezan en la misma línea
/// que en la v3.0 (otros programas leen esos CSV).
/// </summary>
public sealed class FpgaTraceExportTests : IDisposable
{
    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), "operador1", "Tektronix FCA3100 SIM00001", IsSimulated: true);
    private static readonly IReadOnlyList<CounterExportInfo> BothCounters =
    [
        new(CounterKind.Fca3100, "Tektronix FCA3100 SIM00001", true, null),
        new(CounterKind.Fpga, "ElectronicaLab ContadorFPGA SIM-FPGA", true, -16),
    ];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLabTests", Guid.NewGuid().ToString("N"));
    private readonly CalibrationFileExporter _exporter = new();
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public FpgaTraceExportTests()
    {
        Directory.CreateDirectory(_directory);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        Directory.Delete(_directory, recursive: true);
    }

    private static FpgaMeasurementTrace DefaultTrace => FpgaMeasurementTrace.From(FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = -16 });

    [Fact]
    public async Task Csv_Both_AddsFilterAndInputLines_AtTheEndOfTheFile_DataTableUnchanged()
    {
        // Arrange
        CalibrationDocument plain = SeriesTestData.Both(points: 2, rows: 2);
        CalibrationDocument traced = plain with { FpgaConfigurations = [DefaultTrace] };

        // Act
        string[] before = await CsvLinesAsync(plain, [new(CounterKind.Fca3100, "x", true, null), new(CounterKind.Fpga, "y", true, -16)], "antes.csv");
        string[] after = await CsvLinesAsync(traced, BothCounters, "despues.csv");

        // Assert: el bloque de cabecera termina con la corrección ppm, como en la v3.0
        int ppm = Array.FindIndex(after, line => line.StartsWith("Corrección de base de tiempo del FPGA [ppm];", StringComparison.Ordinal));
        Assert.True(ppm > 0);  // El ppm usado sale de las lecturas guardadas (0 en estos datos de prueba).
        Assert.StartsWith("Punto 1 · ", after[ppm + 1], StringComparison.Ordinal);

        // Assert: metadatos nuevos en las 4 últimas líneas del archivo
        Assert.Equal(
            [
                "Filtro de ruido del FPGA, patrón [ns];200",
                "Filtro de ruido del FPGA, IBP [ns];200",
                "Entrada del FPGA, patrón;C1 · fuente 1 (BNC1 5 V) · flanco subida",
                "Entrada del FPGA, IBP;C2 · fuente 3 (BNC2 5 V) · flanco subida",
            ],
            after.TakeLast(4));

        // Assert: la tabla de datos (cabecera y filas) es idéntica, con las mismas columnas en el mismo orden.
        Assert.Equal(DataRows(before), DataRows(after));
    }

    [Fact]
    public async Task Csv_TableHeader_IsOnTheSameLineAndWithTheSameTextAsInVersion30()
    {
        // Arrange: «Ambos», 2 puntos volumen–volumen. En la v3.0 la cabecera de la tabla era la línea 23 (1 título + 12 de
        // metadatos + 2 × 4 de cada punto + 1 en blanco), con este texto exacto (tomado de un CSV exportado con la v3.0).
        CalibrationDocument traced = SeriesTestData.Both(points: 2, rows: 2) with { FpgaConfigurations = [DefaultTrace] };
        const int Version30HeaderLine = 23;

        // Act
        string[] lines = await RawCsvLinesAsync(traced, BothCounters, "v30.csv");

        // Assert
        int header = Array.FindIndex(lines, line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal)) + 1;
        Assert.Equal(Version30HeaderLine, header);
        Assert.Equal(Version30TableHeader, lines[header - 1]);
        Assert.Equal(string.Empty, lines[header - 2]);
        Assert.Equal("Corrección de base de tiempo del FPGA [ppm];0", lines[13 - 1]);
        Assert.StartsWith("Punto 2 · Punto terminado;", lines[header - 3], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_TableIsFollowedByABlankLineAndTheFpgaTrace()
    {
        CalibrationDocument traced = SeriesTestData.Both(points: 1, rows: 2) with { FpgaConfigurations = [DefaultTrace] };

        string[] lines = await RawCsvLinesAsync(traced, BothCounters, "fin.csv");

        // 2 filas × 2 contadores después de la cabecera, una línea en blanco y las 4 del FPGA (y el último salto de línea).
        int header = Array.FindIndex(lines, line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal));
        Assert.Equal(string.Empty, lines[header + 5]);
        Assert.StartsWith(SeriesTableLayout.FpgaReferenceFilterKey + ";", lines[header + 6], StringComparison.Ordinal);
        Assert.Equal(header + 11, lines.Length);
    }

    [Fact]
    public async Task Csv_FcaOnly_HasNoFpgaLines()
    {
        CalibrationDocument fca = SeriesTestData.Both(points: 1, rows: 2) with { Counters = CounterSelection.Fca3100 };

        string[] lines = await CsvLinesAsync(fca, [], "fca.csv");

        Assert.DoesNotContain(lines, line => line.Contains("FPGA", StringComparison.Ordinal) && line.Contains("Filtro", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Csv_WithoutSavedTrace_WithMeasuredFpgaRows_SaysNotRecorded_NotTheCurrentConfiguration()
    {
        // QA6-001: borrador de la v3.0 ya medido sin traza: la configuración de ahora no es la de la medición.
        CalibrationDocument measured = SeriesTestData.Both(points: 1, rows: 2);
        FpgaMeasurementTrace applied = FpgaMeasurementTrace.From(FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 100 } });

        string[] lines = await CsvLinesAsync(measured, [BothCounters[0], BothCounters[1] with { FpgaConfiguration = applied }], "v30-medido.csv");

        Assert.Contains($"Filtro de ruido del FPGA, patrón [ns];{SeriesTableLayout.NotRecordedText}", lines);
        Assert.Contains($"Entrada del FPGA, IBP;{SeriesTableLayout.NotRecordedText}", lines);
        Assert.DoesNotContain("Filtro de ruido del FPGA, patrón [ns];1000", lines);
    }

    [Fact]
    public async Task Csv_WithoutSavedTrace_NothingMeasuredYet_UsesTheAppliedConfiguration_OrDash()
    {
        // Sin lecturas del FPGA, la configuración aplicada es la que se usará (igual que el factor ppm).
        CalibrationDocument pending = SeriesTestData.Both(points: 1, rows: 2);
        pending = pending with { Points = [pending.Points[0] with { Rows = [.. pending.Points[0].Rows.Select(row => row with { Readings = [] })], IsFinished = false }] };
        FpgaMeasurementTrace applied = FpgaMeasurementTrace.From(FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 100 } });

        string[] fromApplied = await CsvLinesAsync(pending, [BothCounters[0], BothCounters[1] with { FpgaConfiguration = applied }], "aplicada.csv");
        string[] none = await CsvLinesAsync(pending, BothCounters, "sin.csv");

        Assert.Contains("Filtro de ruido del FPGA, patrón [ns];1000", fromApplied);
        Assert.Contains("Filtro de ruido del FPGA, patrón [ns];—", none);
        Assert.Contains("Entrada del FPGA, IBP;—", none);
    }

    [Fact]
    public async Task Excel_WithoutSavedTrace_WithMeasuredFpgaRows_SummarySaysNotRecorded()
    {
        CalibrationDocument measured = SeriesTestData.Both(points: 1, rows: 2);
        string path = Path.Combine(_directory, "v30.xlsx");

        await _exporter.ExportSeriesAsync(measured, Header, [BothCounters[0], BothCounters[1] with { FpgaConfiguration = DefaultTrace }], path);

        using var workbook = new XLWorkbook(path);
        IXLCell key = workbook.Worksheet("Resumen").CellsUsed().Single(cell => cell.GetString() == SeriesTableLayout.FpgaReferenceFilterKey);
        Assert.Equal(SeriesTableLayout.NotRecordedText, key.CellRight().GetString());
    }

    [Fact]
    public async Task Csv_TwoConfigurationsUsed_ListsBoth()
    {
        FpgaMeasurementTrace noFilter = FpgaMeasurementTrace.From(FpgaCounterSettings.Default with { Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 0 } });
        CalibrationDocument traced = SeriesTestData.Both(points: 1, rows: 2) with { FpgaConfigurations = [DefaultTrace, noFilter] };

        string[] lines = await CsvLinesAsync(traced, BothCounters, "dos.csv");

        Assert.Contains("Filtro de ruido del FPGA, patrón [ns];200; 0", lines.Select(line => line.Replace("\"", string.Empty, StringComparison.Ordinal)));
        Assert.Contains("Filtro de ruido del FPGA, IBP [ns];200", lines);
    }

    [Fact]
    public async Task Excel_Summary_HasTheFilterInNanoseconds_AndIsValidOpenXml()
    {
        CalibrationDocument traced = SeriesTestData.Both(points: 1, rows: 2) with { FpgaConfigurations = [DefaultTrace] };
        string path = Path.Combine(_directory, "serie.xlsx");

        await _exporter.ExportSeriesAsync(traced, Header, BothCounters, path);

        using (var workbook = new XLWorkbook(path))
        {
            IXLWorksheet summary = workbook.Worksheet("Resumen");
            IXLCell key = summary.CellsUsed().Single(cell => cell.GetString() == SeriesTableLayout.FpgaReferenceFilterKey);
            Assert.Equal(200, key.CellRight().GetDouble());
            IXLCell input = summary.CellsUsed().Single(cell => cell.GetString() == SeriesTableLayout.FpgaUnderTestInputKey);
            Assert.Equal("C2 · fuente 3 (BNC2 5 V) · flanco subida", input.CellRight().GetString());
        }

        using SpreadsheetDocument document = SpreadsheetDocument.Open(path, false);
        var validator = new OpenXmlValidator(FileFormatVersions.Office2010);
        WorkbookPart workbookPart = document.WorkbookPart!;
        S.Sheet sheet = workbookPart.Workbook.Descendants<S.Sheet>().Single(candidate => candidate.Name == "Resumen");
        var part = (WorksheetPart)workbookPart.GetPartById(sheet.Id!);
        List<ValidationErrorInfo> errors = [.. validator.Validate(part.Worksheet)];
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(error => $"{error.Path?.XPath}: {error.Description}")));
    }

    [Fact]
    public async Task Draft_RoundTrip_KeepsTheFpgaConfigurations_AndDropsInvalidOnes()
    {
        using var store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<SeriesDraftFileStore>.Instance);
        CalibrationDocument traced = SeriesTestData.Both(points: 1, rows: 2) with { FpgaConfigurations = [DefaultTrace] };

        await store.SaveAsync(traced);
        CalibrationDocument loaded = (await store.LoadAsync())!;

        FpgaMeasurementTrace trace = Assert.Single(loaded.FpgaConfigurations);
        Assert.True(trace.SameAs(DefaultTrace));

        // Un valor manipulado (filtro 999) se descarta sin perder las mediciones.
        JsonObject json = JsonNode.Parse(await File.ReadAllTextAsync(store.FilePath))!.AsObject();
        json[nameof(CalibrationDocument.FpgaConfigurations)]![0]![nameof(FpgaMeasurementTrace.Reference)]![nameof(FpgaChannelSettings.FilterCycles)] = 999;
        await File.WriteAllTextAsync(store.FilePath, json.ToJsonString());
        CalibrationDocument tampered = (await store.LoadAsync())!;
        Assert.Empty(tampered.FpgaConfigurations);
        Assert.True(tampered.HasMeasuredRows);
    }

    [Fact]
    public async Task Draft_WithoutTheField_LoadsWithEmptyConfigurations()
    {
        using var store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<SeriesDraftFileStore>.Instance);
        await store.SaveAsync(SeriesTestData.Both(points: 1, rows: 2));
        JsonObject json = JsonNode.Parse(await File.ReadAllTextAsync(store.FilePath))!.AsObject();
        json.Remove(nameof(CalibrationDocument.FpgaConfigurations));
        await File.WriteAllTextAsync(store.FilePath, json.ToJsonString());

        CalibrationDocument loaded = (await store.LoadAsync())!;

        Assert.Empty(loaded.FpgaConfigurations);
    }

    // Cabecera de la tabla del CSV de la v3.0 («Ambos», volumen–volumen).
    private const string Version30TableHeader =
        "Punto;N.º;Estado;Caudal patrón [L/min];Caudal IBP [L/min];Frecuencia patrón [Hz];Frecuencia IBP [Hz];Pulsos patrón;Pulsos IBP;"
        + "Volumen patrón [L];Volumen IBP [L];Temperatura patrón [°C];Temperatura IBP [°C];Presión patrón [kPa];Presión IBP [kPa];"
        + "Tiempo de compuerta [s];Frecuencia patrón N/t [Hz];Frecuencia IBP N/t [Hz];Nota;Contador";

    // Cabecera y filas de la tabla (sin las líneas del FPGA que van detrás).
    private static List<string> DataRows(string[] lines) =>
        lines.SkipWhile(line => !line.StartsWith("Punto;N.º;", StringComparison.Ordinal))
            .TakeWhile(line => !line.StartsWith("Filtro de ruido del FPGA", StringComparison.Ordinal))
            .ToList();

    private async Task<string[]> CsvLinesAsync(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters, string name) =>
        (await RawCsvLinesAsync(calibration, counters, name)).Where(line => line.Length > 0).ToArray();

    private async Task<string[]> RawCsvLinesAsync(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters, string name)
    {
        string path = Path.Combine(_directory, name);
        await _exporter.ExportSeriesAsync(calibration, Header, counters, path);
        return (await File.ReadAllTextAsync(path, Encoding.UTF8)).Split("\r\n");
    }
}
