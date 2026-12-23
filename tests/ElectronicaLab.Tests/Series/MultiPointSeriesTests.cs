using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Domain.Auditing;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Series;

namespace ElectronicaLab.Tests.Series;

/// <summary>Calibración de varios puntos: validación por punto, cálculo independiente de cada bloque, exportación y auditoría.</summary>
public sealed class MultiPointSeriesTests : IDisposable
{
    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero), "operador1", "Tektronix FCA3100 SIM00001", IsSimulated: true);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLabTests", Guid.NewGuid().ToString("N"));
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private readonly BibliotecaInstrumentos _library = BibliotecaInstrumentos.PorDefecto();

    public MultiPointSeriesTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        Directory.Delete(_directory, recursive: true);
    }

    /// <summary>Dos puntos completos con caudales distintos (≈150 y ≈300 L/min).</summary>
    private static CalibrationDocument TwoPoints(CalibrationMethod method = CalibrationMethod.VolumeVolume, double? secondDensity = SeriesTestData.ReferenceDensity)
    {
        SeriesDocument first = SeriesTestData.Completed(method, rows: 3);
        List<SeriesRow> fast = Enumerable.Range(1, 3).Select(number => SeriesTestData.CompletedRow(number, 60_000 + number, 60_200 + number)).ToList();
        return new CalibrationDocument(
            first.Settings,
            [
                FlowPointDocument.FromSeriesRows(first.Rows, true, first.ReferenceDensity),
                FlowPointDocument.FromSeriesRows(fast, true, method == CalibrationMethod.MassVolume ? secondDensity : null),
            ]);
    }

    [Fact]
    public void CalculateAll_ComputesEachPointWithItsOwnRows()
    {
        // Arrange
        CalibrationDocument calibration = TwoPoints();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, new DateTime(2026, 11, 24));
        var calculator = new CalibrationCalculator();

        // Act
        IReadOnlyList<PointCalculation> points = calculator.CalculateAll(calibration, inputs, _library);

        // Assert: cada punto da lo mismo que calcular su serie sola (las fórmulas de una serie no cambian).
        Assert.Equal(2, points.Count);
        Assert.All(points, point => Assert.True(point.IsValid));
        for (int index = 0; index < points.Count; index++)
        {
            CalibrationOutcome alone = calculator.Calculate(calibration.PointSeries(index), inputs, _library);
            Assert.Equal(alone.MeterFactor, points[index].Outcome!.MeterFactor, 12);
            Assert.Equal(alone.ReportedUncertaintyPercent, points[index].Outcome!.ReportedUncertaintyPercent, 12);
        }

        Assert.True(points[1].Outcome!.Point.Caudal > 1.9 * points[0].Outcome!.Point.Caudal);
        Assert.StartsWith("Punto 2 · Q = ", points[1].Label, StringComparison.Ordinal);
    }

    [Fact]
    public void CalculateAll_MassVolume_UsesTheDensityOfEachPoint()
    {
        // Arrange
        CalibrationDocument calibration = TwoPoints(CalibrationMethod.MassVolume, secondDensity: 997.0);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.MassVolume, new DateTime(2026, 11, 24));

        // Act
        IReadOnlyList<PointCalculation> points = new CalibrationCalculator().CalculateAll(calibration, inputs, _library);

        // Assert
        Assert.Equal(SeriesTestData.ReferenceDensity, points[0].Outcome!.StandardDensityUsed);
        Assert.Equal(997.0, points[1].Outcome!.StandardDensityUsed);
    }

    [Fact]
    public void CalculateAll_UsesTheAmbientOfEachPoint()
    {
        // Arrange
        CalibrationDocument calibration = TwoPoints();
        calibration = calibration with { Points = [calibration.Points[0] with { AmbientInitial = new AmbientReading(18, 50, 654) }, calibration.Points[1]] };
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, new DateTime(2026, 11, 24))
            with { AmbientInitial = new AmbientReading(30, 30, 1000) };

        // Act
        IReadOnlyList<PointCalculation> points = new CalibrationCalculator().CalculateAll(calibration, inputs, _library);

        // Assert
        Assert.Equal(654, points[0].Inputs.AmbientInitial!.PressureHectopascal);
        Assert.Null(points[1].Inputs.AmbientInitial);
        Assert.Contains(points[1].Outcome!.Warnings, warning => warning.Contains("condiciones ambientales", StringComparison.Ordinal));
        Assert.DoesNotContain(points[0].Outcome!.Warnings, warning => warning.Contains("condiciones ambientales", StringComparison.Ordinal));
    }

    [Fact]
    public void CalculateAll_APointWithMissingData_DoesNotStopTheOthers()
    {
        // Arrange
        CalibrationDocument calibration = TwoPoints();
        FlowPointDocument broken = calibration.Points[1] with { Rows = [calibration.Points[1].Rows[0] with { UnderTestTemperatureCelsius = null }] };
        calibration = calibration with { Points = [calibration.Points[0], broken] };
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, new DateTime(2026, 11, 24));

        // Act
        IReadOnlyList<PointCalculation> points = new CalibrationCalculator().CalculateAll(calibration, inputs, _library);

        // Assert
        Assert.True(points[0].IsValid);
        Assert.False(points[1].IsValid);
        Assert.Contains("Temperatura IBP", points[1].ErrorMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void Validator_OnePoint_KeepsTheUsualMessages()
    {
        CalibrationDocument calibration = CalibrationDocument.FromSeries(SeriesTestData.Completed() with { Rows = [SeriesTestData.CompletedRow(1) with { ReferencePressureKilopascal = null }] });

        string problem = Assert.Single(CalibrationCompletionValidator.Validate(calibration));

        Assert.StartsWith("Fila 1:", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void Validator_SeveralPoints_PrefixesThePoint()
    {
        CalibrationDocument calibration = TwoPoints();
        calibration = calibration with { Points = [calibration.Points[0], calibration.Points[1] with { Rows = [calibration.Points[1].Rows[0] with { ReferenceTemperatureCelsius = 250 }] }] };

        string problem = Assert.Single(CalibrationCompletionValidator.Validate(calibration));

        Assert.StartsWith("Punto 2 · Fila 1:", problem, StringComparison.Ordinal);
        Assert.Contains("Temperatura patrón", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportSeries_Xlsx_HasSummaryAndOneSheetPerPoint()
    {
        string path = Path.Combine(_directory, "serie.xlsx");

        await new CalibrationFileExporter().ExportSeriesAsync(TwoPoints(CalibrationMethod.MassVolume, 997.5), Header, [], path);

        using var workbook = new XLWorkbook(path);
        Assert.Equal(["Resumen", "Punto 1", "Punto 2"], workbook.Worksheets.Select(sheet => sheet.Name));
        IXLWorksheet second = workbook.Worksheet("Punto 2");
        Assert.Contains(second.CellsUsed(), cell => cell.GetString() == "Densidad del patrón [kg/m³]");
        Assert.Contains(second.CellsUsed(), cell => cell.DataType == XLDataType.Number && cell.GetDouble() == 997.5);
        IXLCell header = second.CellsUsed().Single(cell => cell.GetString() == "N.º");
        Assert.Equal("Pulsos patrón", second.Cell(header.Address.RowNumber, 7).GetString());
        Assert.Equal(60_001, second.Cell(header.Address.RowNumber + 1, 7).GetValue<long>());
        IXLWorksheet summary = workbook.Worksheet("Resumen");
        Assert.Contains(summary.CellsUsed(), cell => cell.GetString() == "Caudal IBP medio [L/min]");
        Assert.Contains(summary.CellsUsed(), cell => cell.GetString().StartsWith("Punto 2 · Q = ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExportSeries_Csv_HasAPointColumn_AndPerPointHeaderLines()
    {
        // Arrange
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
        string path = Path.Combine(_directory, "serie.csv");
        CalibrationDocument calibration = TwoPoints(CalibrationMethod.MassVolume, 997.5);

        // Act
        await new CalibrationFileExporter().ExportSeriesAsync(calibration, Header, [], path);

        // Assert
        string[] lines = (await File.ReadAllTextAsync(path, Encoding.UTF8)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line == "Puntos de caudal;2");
        Assert.Contains(lines, line => line == "Punto 1 · Densidad del patrón [kg/m³];998,2");
        Assert.Contains(lines, line => line == "Punto 2 · Densidad del patrón [kg/m³];997,5");
        Assert.Single(lines, line => line.StartsWith("Punto;N.º;Estado;", StringComparison.Ordinal));
        Assert.Equal(3, lines.Count(line => line.StartsWith("1;", StringComparison.Ordinal)));
        Assert.Equal(3, lines.Count(line => line.StartsWith("2;", StringComparison.Ordinal)));
        Assert.Contains(lines, line => line.StartsWith("2;1;Completa;", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExportSeries_Csv_StillNeutralisesFormulasInText()
    {
        // Arrange: una nota de fila que empieza por «=» no debe ejecutarse al abrir el CSV en Excel.
        string path = Path.Combine(_directory, "serie.csv");
        CalibrationDocument calibration = TwoPoints();
        calibration = calibration with
        {
            Points = [calibration.Points[0], calibration.Points[1] with { Rows = [.. calibration.Points[1].Rows, PointRow.FromSeriesRow(SeriesTestData.PendingRow(4) with { Note = "=HYPERLINK(\"http://x\")" })] }],
        };

        // Act
        await new CalibrationFileExporter().ExportSeriesAsync(calibration, Header, [], path);

        // Assert
        string text = await File.ReadAllTextAsync(path);
        Assert.Contains("'=HYPERLINK", text, StringComparison.Ordinal);
        Assert.DoesNotContain(";=HYPERLINK", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportResults_Xlsx_HasSummaryAndMeasurementsResultsAndBudgetPerPoint()
    {
        // Arrange
        string path = Path.Combine(_directory, "resultados.xlsx");
        CalibrationDocument calibration = TwoPoints();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, new DateTime(2026, 11, 24));
        IReadOnlyList<PointCalculation> points = new CalibrationCalculator().CalculateAll(calibration, inputs, _library);

        // Act
        await new CalibrationFileExporter().ExportResultsAsync(new CalibrationResultsExport(calibration, Header, [], inputs, [new CounterCalculation(CounterKind.Fca3100, points)], null), path);

        // Assert
        using var workbook = new XLWorkbook(path);
        Assert.Equal(
            ["Resumen", "Punto 1", "MF y error P1", "Incertidumbre P1", "Punto 2", "MF y error P2", "Incertidumbre P2", "Gráficas"],
            workbook.Worksheets.Select(sheet => sheet.Name));
        IXLWorksheet summary = workbook.Worksheet("Resumen");
        IXLCell mfHeader = summary.CellsUsed().Single(cell => cell.GetString() == "MF");
        Assert.Equal(points[0].Outcome!.MeterFactor, summary.Cell(mfHeader.Address.RowNumber + 1, mfHeader.Address.ColumnNumber).GetDouble(), 12);
        Assert.Equal(points[1].Outcome!.MeterFactor, summary.Cell(mfHeader.Address.RowNumber + 2, mfHeader.Address.ColumnNumber).GetDouble(), 12);
        Assert.Contains(workbook.Worksheet("Incertidumbre P2").CellsUsed(), cell => cell.GetString() == "Factor de cobertura k");
    }

    [Fact]
    public async Task PointAudit_WritesAddedAndRemovedWithTheSessionUser()
    {
        // Arrange
        IAuditLog audit = Substitute.For<IAuditLog>();
        ISessionService session = Substitute.For<ISessionService>();
        var user = new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch);
        session.Current.Returns(user);
        var sut = new CalibrationPointAudit(session, audit);

        // Act
        await sut.PointAddedAsync(2, 2);
        await sut.PointRemovedAsync(2, 5, 1);

        // Assert
        await audit.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.EventType == AuditEventType.CalibrationPointAdded && entry.UserId == user.UserId && entry.Detail == "punto=2; puntos=2"),
            Arg.Any<CancellationToken>());
        await audit.Received(1).WriteAsync(
            Arg.Is<AuditEvent>(entry => entry.EventType == AuditEventType.CalibrationPointRemoved && entry.UserName == "ana" && entry.Detail == "punto=2; filas-medidas=5; puntos=1"),
            Arg.Any<CancellationToken>());
    }
}
