using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Visa;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.Instruments.Fpga;
using ElectronicaLab.Tests.Series;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using C = DocumentFormat.OpenXml.Drawing.Charts;

namespace ElectronicaLab.Tests.Qa.Iteration4;

/// <summary>
/// QA iteración 4: dos contadores (FCA3100, FPGA o «Ambos»). Seguridad OT (COM11 por cualquier vía), robustez del cliente
/// FPGA, exactitud por contador y de la corrección ppm, migración del borrador y exportación con gráficas nativas.
/// Nunca abre puertos reales: FCA3100 con un doble de la fábrica VISA y FPGA con su simulador; archivos en %TEMP%.
/// </summary>
public sealed class TwoCountersQaTests : IDisposable
{
    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero), "qa", "Tektronix FCA3100 SIM00001", IsSimulated: true);
    private static readonly IReadOnlyList<CounterExportInfo> BothCounters =
    [
        new(CounterKind.Fca3100, "Tektronix FCA3100 SIM00001", true, null),
        new(CounterKind.Fpga, "IBMETRO CONTADOR-FPGA SIM", true, -16),
    ];

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-qa4", Guid.NewGuid().ToString("N"));
    private readonly BibliotecaInstrumentos _library = BibliotecaInstrumentos.PorDefecto();
    private readonly CultureInfo _culture = CultureInfo.CurrentCulture;

    public TwoCountersQaTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _culture;
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    // ---------------------------------------------------------------- Seguridad OT: COM11 por VISA (FCA3100)

    [Theory(Skip = "QA4-001: el FCA3100 abre por VISA cualquier recurso escrito a mano (ASRL11::INSTR o el alias COM11) y le envía *CLS y *IDN?")]
    [InlineData("ASRL11::INSTR")]
    [InlineData("asrl11::instr")]
    [InlineData("COM11")]
    [InlineData("ASRL11")]
    public async Task Fca3100Connect_SerialVisaResourceOfTheCnc_NeverReachesVisaOpen(string resource)
    {
        // Arrange: fábrica VISA de prueba (no toca el sistema); si se llegara a abrir, «no encontrado».
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        factory.Open(Arg.Any<string>(), Arg.Any<TimeSpan>()).Returns(_ => throw new InstrumentException(InstrumentErrorKind.NotFound, "no"));
        using var client = new Fca3100Client(
            factory,
            Options.Create(new Fca3100Options { ConnectAttempts = 1 }),
            TimeProvider.System,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<Fca3100Client>.Instance);

        // Act
        await Assert.ThrowsAsync<InstrumentException>(() => client.ConnectAsync(resource));

        // Assert: COM11 no debe llegar nunca a viOpen (ni por su nombre VISA ni por su alias).
        factory.DidNotReceiveWithAnyArgs().Open(default!, default);
    }

    // ---------------------------------------------------------------- Cliente FPGA

    [Fact(Skip = "QA4-002: «Borrar alarmas» (CLR) del diálogo FPGA durante una compuerta del asistente cancela la espera con OperationCanceledException: el orquestador lo toma como «Parar» y descarta también la lectura del FCA3100")]
    public async Task FpgaClear_DuringActiveGate_GateWaitFailsAsInstrumentError_NotAsUserCancellation()
    {
        // Arrange
        using var rig = new FpgaTestRig();
        await rig.ConnectAsync();
        await rig.Client.ClearAsync();
        await rig.Client.StartGateAsync(10_000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(30));

        // Act: otro punto de la UI (diálogo «Conexión contador FPGA») borra conteos y alarmas mientras se mide.
        await rig.Client.ClearAsync();
        Exception? ex = await Record.ExceptionAsync(() => wait.WaitAsync(TimeSpan.FromSeconds(5)));

        // Assert: debe ser un fallo del equipo (invalida solo la lectura del FPGA), no una cancelación del usuario.
        Assert.IsType<InstrumentException>(ex);
    }

    [Fact]
    public async Task FpgaClear_DuringActiveGate_CurrentBehaviour_IsCancellation()
    {
        // Evidencia de QA4-002 (comportamiento actual, la prueba pasa): la espera termina con TaskCanceledException.
        using var rig = new FpgaTestRig();
        await rig.ConnectAsync();
        await rig.Client.ClearAsync();
        await rig.Client.StartGateAsync(10_000);
        Task<(FpgaCounts Final, FpgaAlarms Alarms)> wait = rig.Client.WaitForGateEndAsync(TimeSpan.FromSeconds(30));

        await rig.Client.ClearAsync();
        Exception? ex = await Record.ExceptionAsync(() => wait.WaitAsync(TimeSpan.FromSeconds(5)));

        Assert.IsAssignableFrom<OperationCanceledException>(ex);
    }

    [Fact]
    public async Task FpgaPulseCounter_WithSimulatedMinus16Ppm_AndCorrectionMinus16_RecoversTrueFlowAndFrequency()
    {
        // Arrange: el simulador mide f·(1 − 16e-6); la corrección configurada es la misma desviación (−16 ppm).
        using var rig = new FpgaTestRig(frequencyErrorPpm: -16);
        var counter = new FpgaPulseCounter(rig.Client, rig.Clock, TimeSpan.FromSeconds(3));
        await rig.Client.ConnectAsync(SimulatedFpgaPort, FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = -16 });
        TimeSpan gate = TimeSpan.FromSeconds(100);

        // Act
        await counter.PrepareGateAsync(gate, CancellationToken.None);
        CounterGateStart start = await counter.StartGateAsync(CancellationToken.None);
        Task<CounterGateResult> complete = counter.CompleteGateAsync(start, gate, CancellationToken.None);
        rig.Clock.Advance(gate);
        CounterGateResult result = await complete;
        CounterFrequencies frequencies = await counter.MeasureFrequenciesAsync(CancellationToken.None);

        // Assert: tiempo corregido = crudo·(1 + ppm·1e-6) y caudal/frecuencia corregidos ≈ señal real.
        Assert.Equal(-16, result.TimeBaseCorrectionPpm);
        Assert.Equal(100.0 * (1 - 16e-6), result.Duration.TotalSeconds, 6);
        Assert.Equal(rig.Signal.ReferenceHz, result.ReferencePulses / result.Duration.TotalSeconds, 0.02);
        Assert.Equal(rig.Signal.ReferenceHz, frequencies.ReferenceHz!.Value, rig.Signal.ReferenceHz * 1e-7);
        Assert.Equal(rig.Signal.UnderTestHz, frequencies.UnderTestHz!.Value, rig.Signal.UnderTestHz * 1e-7);
    }

    // ---------------------------------------------------------------- Exactitud por contador y comparación

    [Fact]
    public void CalculateAllCounters_Both_EachCounterIdenticalToDirectEngineOnItsProjection()
    {
        // Arrange
        CalibrationDocument both = SeriesTestData.Both(points: 3, rows: 5);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, both.Settings.Method, new DateTime(2026, 12, 1));
        var calculator = new CalibrationCalculator();

        // Act
        IReadOnlyList<CounterCalculation> all = calculator.CalculateAllCounters(both, inputs, _library);

        // Assert
        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], all.Select(calculation => calculation.Counter));
        foreach (CounterCalculation calculation in all)
        {
            for (int index = 0; index < both.Points.Count; index++)
            {
                CalibrationOutcome direct = calculator.Calculate(both.PointSeries(index, calculation.Counter), inputs, _library);
                CalibrationOutcome viaCounters = calculation.Points[index].Outcome!;
                Assert.Equal(direct.Statistics, viaCounters.Statistics);
                Assert.Equal(direct.Rows.Select(row => row.MeterFactor), viaCounters.Rows.Select(row => row.MeterFactor));
                Assert.Equal(System.Text.Json.JsonSerializer.Serialize(direct.Point), System.Text.Json.JsonSerializer.Serialize(viaCounters.Point));
            }
        }
    }

    [Fact]
    public void Comparison_ExcludesNonSimultaneousRows_AndSuggestsAppliedPlusMeasuredPpm()
    {
        // Arrange: 3 filas; la 2 es «no simultánea» (sin diferencia de arranque). FPGA con +20 ppm de frecuencia y 5 ppm aplicados.
        PointRow Row(int n, double? skew)
        {
            CounterReading fca = SeriesTestData.Reading(CounterKind.Fca3100, 30_000, 30_090);
            CounterReading fpga = SeriesTestData.Reading(CounterKind.Fpga, 30_000, 30_090, ppm: 5) with
            {
                ReferenceFrequencyHz = fca.ReferenceFrequencyHz * (1 + 20e-6),
                UnderTestFrequencyHz = fca.UnderTestFrequencyHz * (1 + 20e-6),
            };
            return new PointRow(n, [fca, fpga], 20, 20, 250, 240, skew);
        }

        var calibration = new CalibrationDocument(SeriesTestData.Settings(rows: 3), [new FlowPointDocument([Row(1, 2), Row(2, null), Row(3, 4)], true)])
        {
            Counters = CounterSelection.Both,
        };

        // Act
        CounterComparisonReport report = CounterComparison.Build(calibration, []);

        // Assert
        CounterPointComparison point = Assert.Single(report.Points);
        Assert.Equal([1, 3], point.Rows.Select(row => row.RowNumber));
        Assert.Equal(1, point.NonSimultaneousRows);
        Assert.Equal(20, report.Validation.ReferenceFrequencyPpm.Mean!.Value, 6);
        Assert.Equal(25, report.Validation.SuggestedCorrectionPpm);
        Assert.Equal(3, report.Validation.StartSkewMilliseconds.Mean);
    }

    // ---------------------------------------------------------------- Exportación

    [Fact]
    public async Task ExportResults_Both10Points_WholePackageValidOpenXml_SheetNamesAtMost31AndUnique()
    {
        // Arrange: máximo de puntos (10) con «Ambos»: los nombres más largos («Incertidumbre P10 FPGA»).
        CalibrationDocument both = SeriesTestData.Both(points: CalibrationDocument.MaxPoints, rows: 3);
        string path = Path.Combine(_directory, "ambos-10.xlsx");

        // Act
        await new CalibrationFileExporter().ExportResultsAsync(Results(both, BothCounters), path);

        // Assert: todo el paquete (no solo las partes de gráfico) valida y las relaciones del dibujo existen.
        using (SpreadsheetDocument document = SpreadsheetDocument.Open(path, false))
        {
            var validator = new OpenXmlValidator(FileFormatVersions.Office2010);
            List<ValidationErrorInfo> errors = validator.Validate(document).ToList();
            Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Take(20).Select(error => $"{error.Part?.Uri} {error.Path?.XPath}: {error.Description}")));
            foreach (WorksheetPart sheet in document.WorkbookPart!.WorksheetParts.Where(part => part.DrawingsPart is not null))
            {
                DrawingsPart drawings = sheet.DrawingsPart!;
                foreach (C.ChartReference reference in drawings.WorksheetDrawing.Descendants<C.ChartReference>())
                {
                    ChartPart chart = Assert.IsType<ChartPart>(drawings.GetPartById(reference.Id!));
                    Assert.All(chart.ChartSpace.Descendants<C.ScatterChartSeries>(), series =>
                    {
                        Assert.Single(series.Descendants<C.XValues>());
                        Assert.Single(series.Descendants<C.YValues>());
                    });
                }
            }
        }

        using var workbook = new XLWorkbook(path);
        List<string> names = workbook.Worksheets.Select(sheet => sheet.Name).ToList();
        Assert.All(names, name => Assert.True(name.Length <= 31, name));
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains("Incertidumbre P10 FPGA", names);
        Assert.Contains(CalibrationFileExporter.ChartsSheet, names);
    }

    [Fact]
    public async Task ExportResults_SingleCounter_WholePackageValidOpenXml()
    {
        CalibrationDocument single = SeriesTestData.Both(points: 2, rows: 3) with { Counters = CounterSelection.Fca3100 };
        single = single with
        {
            Points = single.Points.Select(point => point with { Rows = point.Rows.Select(row => row with { Readings = [row.ReadingFor(CounterKind.Fca3100)!], StartSkewMilliseconds = null }).ToList() }).ToList(),
        };
        string path = Path.Combine(_directory, "uno.xlsx");

        await new CalibrationFileExporter().ExportResultsAsync(Results(single, []), path);

        using SpreadsheetDocument document = SpreadsheetDocument.Open(path, false);
        List<ValidationErrorInfo> errors = new OpenXmlValidator(FileFormatVersions.Office2010).Validate(document).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Take(20).Select(error => $"{error.Part?.Uri} {error.Path?.XPath}: {error.Description}")));
    }

    [Fact]
    public async Task ExportSeriesCsv_Both_NoteWithFormula_IsNeutralised_AndContadorStaysLast()
    {
        // Arrange
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
        CalibrationDocument both = SeriesTestData.Both(points: 1, rows: 2);
        FlowPointDocument point = both.Points[0];
        PointRow first = point.Rows[0];
        CounterReading fpga = first.ReadingFor(CounterKind.Fpga)! with { Note = "=HYPERLINK(\"http://x\";\"y\")" };
        both = both with { Points = [point with { Rows = [first with { Readings = [first.ReadingFor(CounterKind.Fca3100)!, fpga] }, point.Rows[1]] }] };
        string path = Path.Combine(_directory, "ambos.csv");

        // Act
        await new CalibrationFileExporter().ExportSeriesAsync(both, Header, BothCounters, path);

        // Assert
        string text = await File.ReadAllTextAsync(path, Encoding.UTF8);
        Assert.DoesNotContain(";=HYPERLINK", text, StringComparison.Ordinal);
        Assert.DoesNotContain(";\"=HYPERLINK", text, StringComparison.Ordinal);
        string header = text.Split("\r\n").Single(line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal));
        Assert.EndsWith(";Contador", header, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Borrador formato 3

    [Theory]
    [InlineData("serie-borrador-v1-en-curso.json", SeriesDraftFileStore.LegacyBackupFileName)]
    [InlineData("serie-borrador-v1-terminada.json", SeriesDraftFileStore.LegacyBackupFileName)]
    [InlineData("serie-borrador-v2-dos-puntos.json", SeriesDraftFileStore.Version2BackupFileName)]
    public async Task OpenAndSave_RealFixtures_MigrateToVersion3_KeepIntactCopy_AndCompletedPulsesSurvive(string fixture, string backupName)
    {
        // Arrange
        using var store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<SeriesDraftFileStore>.Instance);
        string source = Path.Combine(AppContext.BaseDirectory, "Series", "Fixtures", fixture);
        byte[] original = await File.ReadAllBytesAsync(source);
        await File.WriteAllBytesAsync(store.FilePath, original);
        long originalPulseSum = SumPulses(JsonNode.Parse(original)!);

        // Act
        SeriesDraftOpenResult opened = await store.OpenAsync();
        await store.SaveAsync(opened.Draft!);
        CalibrationDocument? reloaded = await store.LoadAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.Loaded, opened.Status);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(_directory, backupName)));
        Assert.Equal(3, (int)JsonNode.Parse(await File.ReadAllTextAsync(store.FilePath))!["Version"]!);
        Assert.Equal(CounterSelection.Fca3100, reloaded!.Counters);
        long migratedPulseSum = reloaded.Points.SelectMany(p => p.Rows).SelectMany(r => r.Readings).Where(r => r.IsCompleted).Sum(r => r.ReferencePulses + r.UnderTestPulses);
        Assert.Equal(originalPulseSum, migratedPulseSum);
    }

    private const string SimulatedFpgaPort = ElectronicaLab.Infrastructure.Instruments.Fpga.SimulatedFpgaTransportFactory.SimulatedPortName;

    private static long SumPulses(JsonNode root)
    {
        IEnumerable<JsonNode?> rows = root["Points"] is JsonArray points
            ? points.SelectMany(point => point!["Rows"]!.AsArray())
            : root["Rows"]!.AsArray();
        return rows
            .Where(row => (string?)row!["Status"] == "Completed")
            .Sum(row => (long)row!["ReferencePulses"]! + (long)row["UnderTestPulses"]!);
    }

    private CalibrationResultsExport Results(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters)
    {
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, calibration.Settings.Method, new DateTime(2026, 12, 1));
        IReadOnlyList<CounterCalculation> calculations = new CalibrationCalculator().CalculateAllCounters(calibration, inputs, _library);
        CounterComparisonReport? comparison = calibration.Counters == CounterSelection.Both ? CounterComparison.Build(calibration, calculations) : null;
        return new CalibrationResultsExport(calibration, Header, counters, inputs, calculations, comparison);
    }
}
