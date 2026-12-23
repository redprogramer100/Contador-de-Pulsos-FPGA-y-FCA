using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Infrastructure.Series;

namespace ElectronicaLab.Tests.Series;

/// <summary>Exportación de la serie a CSV (UTF-8 con BOM, «;», decimales de la cultura) y a Excel (ClosedXML).</summary>
public sealed class CalibrationFileExporterTests : IDisposable
{
    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 11, 11, 10, 30, 0, TimeSpan.Zero), "operador1", "Tektronix FCA3100 SIM00001", IsSimulated: true);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLabTests", Guid.NewGuid().ToString("N"));
    private readonly CalibrationFileExporter _exporter = new();
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public CalibrationFileExporterTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public async Task Csv_IsUtf8WithBom_SemicolonSeparated_WithHeaderAndRows()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
        string path = Path.Combine(_directory, "serie.csv");

        await _exporter.ExportSeriesAsync(CalibrationDocument.FromSeries(SeriesTestData.Completed(CalibrationMethod.MassVolume)), Header, [], path);

        byte[] bytes = await File.ReadAllBytesAsync(path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        string[] lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line == "Usuario;operador1");
        Assert.Contains(lines, line => line.StartsWith("Método;Masa", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("KF del patrón [pulsos/kg];100", StringComparison.Ordinal));
        Assert.Contains(lines, line => line == "Punto 1 · Densidad del patrón [kg/m³];998,2");
        Assert.Contains(lines, line => line.StartsWith("Tiempo de medición T [s];120", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("Equipo;Tektronix FCA3100 SIM00001", StringComparison.Ordinal));
        string header = Assert.Single(lines, line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal));
        Assert.Contains("Caudal patrón [kg/min];Caudal IBP [L/min];Frecuencia patrón [Hz];Frecuencia IBP [Hz];Pulsos patrón;Pulsos IBP", header, StringComparison.Ordinal);
        Assert.Contains("Temperatura patrón [°C];Temperatura IBP [°C];Presión patrón [kPa];Presión IBP [kPa];Tiempo de compuerta [s]", header, StringComparison.Ordinal);
        Assert.DoesNotContain("Densidad", header, StringComparison.Ordinal);
        Assert.Contains("Frecuencia patrón N/t [Hz]", header, StringComparison.Ordinal);
        string first = Assert.Single(lines, line => line.StartsWith("1;1;Completa;", StringComparison.Ordinal));
        Assert.Contains(";20,1;", first, StringComparison.Ordinal);
        Assert.DoesNotContain("998,2", first, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Csv_InvariantCulture_UsesPointDecimals_AndVolumeVolumeHasNoDensity()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        string path = Path.Combine(_directory, "serie.csv");

        await _exporter.ExportSeriesAsync(CalibrationDocument.FromSeries(SeriesTestData.Completed(CalibrationMethod.VolumeVolume)), Header, [], path);

        string text = await File.ReadAllTextAsync(path);
        Assert.Contains(";20.1;", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Densidad", text, StringComparison.Ordinal);
        Assert.Contains("Caudal patrón [L/min]", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData("dice \"hola\"", "\"dice \"\"hola\"\"\"")]
    [InlineData("=CMD()", "'=CMD()")]
    [InlineData("+1+1", "'+1+1")]
    [InlineData("-2+3", "'-2+3")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    [InlineData("\t=1+1", "'\t=1+1")]
    [InlineData("\r=1+1", "\"'\r=1+1\"")]
    [InlineData("ana", "ana")]
    [InlineData(null, "")]
    public void FormatCsvField_EscapesSeparatorQuotesAndFormulas(string? value, string expected)
    {
        Assert.Equal(expected, CalibrationFileExporter.FormatCsvField(value));
    }

    [Fact]
    public async Task Xlsx_ContainsHeaderAndOneRowPerMeasurement()
    {
        string path = Path.Combine(_directory, "serie.xlsx");
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.VolumeVolume, rows: 2);
        series = series with { Rows = [.. series.Rows, SeriesTestData.PendingRow(3)] };

        await _exporter.ExportSeriesAsync(CalibrationDocument.FromSeries(series), Header, [], path);

        using var workbook = new XLWorkbook(path);
        Assert.Equal(["Resumen", "Punto 1"], workbook.Worksheets.Select(candidate => candidate.Name));
        Assert.Contains(workbook.Worksheet("Resumen").CellsUsed(), cell => cell.GetString() == "operador1");
        IXLWorksheet sheet = workbook.Worksheet("Punto 1");
        IXLCell headerCell = sheet.CellsUsed().Single(cell => cell.GetString() == "N.º");
        int headerRow = headerCell.Address.RowNumber;
        Assert.Equal("Caudal patrón [L/min]", sheet.Cell(headerRow, 3).GetString());
        Assert.Equal(1, sheet.Cell(headerRow + 1, 1).GetValue<int>());
        Assert.Equal(30_007, sheet.Cell(headerRow + 1, 7).GetValue<long>());
        Assert.Equal("Pendiente", sheet.Cell(headerRow + 3, 2).GetString());
        Assert.True(sheet.Cell(headerRow + 3, 3).IsEmpty());
    }

    [Fact]
    public async Task UnknownExtension_IsRejected()
    {
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            _exporter.ExportSeriesAsync(CalibrationDocument.FromSeries(SeriesTestData.Completed()), Header, [], Path.Combine(_directory, "serie.txt")));
    }

    [Fact]
    public async Task Results_Xlsx_HasMeasurementsResultsAndUncertaintySheets()
    {
        string path = Path.Combine(_directory, "resultados.xlsx");
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.VolumeVolume, rows: 4);
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, CalibrationMethod.VolumeVolume, new DateTime(2026, 11, 11));
        CalibrationDocument calibration = CalibrationDocument.FromSeries(series);
        IReadOnlyList<PointCalculation> points = new CalibrationCalculator().CalculateAll(calibration, inputs, library);

        await _exporter.ExportResultsAsync(new CalibrationResultsExport(calibration, Header, [], inputs, [new CounterCalculation(CounterKind.Fca3100, points)], null), path);

        using var workbook = new XLWorkbook(path);
        Assert.Equal(["Resumen", "Punto 1", "MF y error P1", "Incertidumbre P1", "Gráficas"], workbook.Worksheets.Select(sheet => sheet.Name));
        Assert.Contains(workbook.Worksheet("Incertidumbre P1").CellsUsed(), cell => cell.GetString() == "Factor de cobertura k");
        Assert.Contains(workbook.Worksheet("MF y error P1").CellsUsed(), cell => cell.GetString() == "KF corregido [pulsos/L]");
    }
}
