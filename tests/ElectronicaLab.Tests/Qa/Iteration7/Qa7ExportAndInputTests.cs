using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.Instruments.Fpga;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Qa.Iteration7;

/// <summary>
/// QA7: borrador REAL de la v3.0 (generado con el código de la etiqueta v3.0), CSV con las 4 líneas del FPGA al final,
/// Excel completo con OpenXmlValidator, lectura del filtro en ns por cultura (QA6-003) y COM11 en las rutas nuevas.
/// Archivos en %TEMP%; nunca se abre un puerto real.
/// </summary>
public sealed class Qa7ExportAndInputTests : IDisposable
{
    /// <summary>Borrador guardado por la v3.0 (SeriesDraftFileStore de la etiqueta v3.0, «Ambos», 1 punto, 2 filas).</summary>
    private const string Version30Draft = """
{
  "Settings": {
    "Method": "VolumeVolume",
    "ReferenceKFactor": 100,
    "UnderTestKFactor": 100,
    "GateSeconds": 120,
    "RowCount": 2
  },
  "Points": [
    {
      "Rows": [
        {
          "Number": 1,
          "Readings": [
            {
              "Counter": "Fca3100",
              "Status": "Completed",
              "ReferencePulses": 30007,
              "UnderTestPulses": 30101,
              "GateSeconds": 120,
              "RawGateSeconds": 120,
              "TimeBaseCorrectionPpm": 0,
              "ReferenceFrequencyHz": 250.05833333333334,
              "UnderTestFrequencyHz": 250.84166666666667,
              "Computed": {
                "ReferenceQuantity": 300.07,
                "UnderTestVolumeLiters": 301.01,
                "ReferenceFlowPerMinute": 150.035,
                "UnderTestFlowLitersPerMinute": 150.505,
                "ReferenceFrequencyByCountHz": 250.05833333333334,
                "UnderTestFrequencyByCountHz": 250.84166666666667
              },
              "StartedAt": "1970-01-01T00:00:00+00:00",
              "Note": null
            },
            {
              "Counter": "Fpga",
              "Status": "Completed",
              "ReferencePulses": 30010,
              "UnderTestPulses": 30104,
              "GateSeconds": 120,
              "RawGateSeconds": 120,
              "TimeBaseCorrectionPpm": 0,
              "ReferenceFrequencyHz": 250.08333333333334,
              "UnderTestFrequencyHz": 250.86666666666667,
              "Computed": {
                "ReferenceQuantity": 300.1,
                "UnderTestVolumeLiters": 301.04,
                "ReferenceFlowPerMinute": 150.05,
                "UnderTestFlowLitersPerMinute": 150.52,
                "ReferenceFrequencyByCountHz": 250.08333333333334,
                "UnderTestFrequencyByCountHz": 250.86666666666667
              },
              "StartedAt": "1970-01-01T00:00:00+00:00",
              "Note": null
            }
          ],
          "ReferenceTemperatureCelsius": 20.1,
          "UnderTestTemperatureCelsius": 20.200000000000003,
          "ReferencePressureKilopascal": 250,
          "UnderTestPressureKilopascal": 240,
          "StartSkewMilliseconds": 3
        },
        {
          "Number": 2,
          "Readings": [
            {
              "Counter": "Fca3100",
              "Status": "Completed",
              "ReferencePulses": 30014,
              "UnderTestPulses": 30112,
              "GateSeconds": 120,
              "RawGateSeconds": 120,
              "TimeBaseCorrectionPpm": 0,
              "ReferenceFrequencyHz": 250.11666666666667,
              "UnderTestFrequencyHz": 250.93333333333334,
              "Computed": {
                "ReferenceQuantity": 300.14,
                "UnderTestVolumeLiters": 301.12,
                "ReferenceFlowPerMinute": 150.07,
                "UnderTestFlowLitersPerMinute": 150.56,
                "ReferenceFrequencyByCountHz": 250.11666666666667,
                "UnderTestFrequencyByCountHz": 250.93333333333334
              },
              "StartedAt": "1970-01-01T00:00:00+00:00",
              "Note": null
            },
            {
              "Counter": "Fpga",
              "Status": "Completed",
              "ReferencePulses": 30017,
              "UnderTestPulses": 30115,
              "GateSeconds": 120,
              "RawGateSeconds": 120,
              "TimeBaseCorrectionPpm": 0,
              "ReferenceFrequencyHz": 250.14166666666668,
              "UnderTestFrequencyHz": 250.95833333333334,
              "Computed": {
                "ReferenceQuantity": 300.17,
                "UnderTestVolumeLiters": 301.15,
                "ReferenceFlowPerMinute": 150.085,
                "UnderTestFlowLitersPerMinute": 150.575,
                "ReferenceFrequencyByCountHz": 250.14166666666668,
                "UnderTestFrequencyByCountHz": 250.95833333333334
              },
              "StartedAt": "1970-01-01T00:00:00+00:00",
              "Note": null
            }
          ],
          "ReferenceTemperatureCelsius": 20.2,
          "UnderTestTemperatureCelsius": 20.3,
          "ReferencePressureKilopascal": 250,
          "UnderTestPressureKilopascal": 240,
          "StartSkewMilliseconds": 3
        }
      ],
      "IsFinished": true,
      "ReferenceDensity": null,
      "AmbientInitial": null,
      "AmbientFinal": null
    }
  ],
  "Counters": "Both",
  "Version": 3
}
""";

    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), "operador1", "Tektronix FCA3100 SIM00001", IsSimulated: true);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLabQa7", Guid.NewGuid().ToString("N"));
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public Qa7ExportAndInputTests()
    {
        Directory.CreateDirectory(_directory);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        Directory.Delete(_directory, recursive: true);
    }

    private static IReadOnlyList<CounterExportInfo> CountersNow =>
    [
        new(CounterKind.Fca3100, "FCA", true, null),
        new(CounterKind.Fpga, "FPGA", true, -16, FpgaMeasurementTrace.From(FpgaCounterSettings.Default)),
    ];

    // ---------------- Borrador real de la v3.0 ----------------

    [Fact]
    public async Task Version30Draft_Loads_KeepsAllRows_AndHasNoTrace()
    {
        // Act
        CalibrationDocument draft = await LoadVersion30DraftAsync();

        // Assert
        Assert.Empty(draft.FpgaConfigurations);
        Assert.Equal(CounterSelection.Both, draft.Counters);
        Assert.Equal(2, draft.Points[0].CompletedReadingsFor(CounterKind.Fpga).Count());
        Assert.Equal(2, draft.Points[0].CompletedReadingsFor(CounterKind.Fca3100).Count());
    }

    [Fact]
    public async Task Version30Draft_Csv_TableStartsWhereV30PutIt_AndFpgaLinesAreTheLastFourSayingNotRecorded()
    {
        // Arrange
        CalibrationDocument draft = await LoadVersion30DraftAsync();

        // Act
        string[] lines = await RawCsvLinesAsync(draft, CountersNow, "v30.csv");
        string[] withoutFpga = await RawCsvLinesAsync(draft with { Counters = CounterSelection.Both }, [], "sin-info.csv");

        // Assert: la tabla empieza en la misma línea con y sin datos del contador actual (no depende de la traza)
        int header = Array.FindIndex(lines, line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal));
        Assert.Equal(Array.FindIndex(withoutFpga, line => line.StartsWith("Punto;N.º;", StringComparison.Ordinal)), header);
        string[] content = lines.Where(line => line.Length > 0).ToArray();
        Assert.All(content.TakeLast(4), line => Assert.EndsWith(";" + SeriesTableLayout.NotRecordedText, line, StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains(";200", StringComparison.Ordinal) && line.StartsWith("Filtro de ruido", StringComparison.Ordinal));
        Assert.EndsWith(";FPGA", content[^5], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Version30Draft_ResumedInV31_RowsMeasuredInV30_AreNotAttributedToTheV31Filter()
    {
        // QA6-001 (parcial): al reanudar un borrador v3.0 en la v3.1 y pulsar «Iniciar», AcquisitionPageViewModel
        // .RecordFpgaConfiguration añade la traza actual (200 ns) a una lista vacía. El export ya no sabe que las filas
        // de la v3.0 se midieron sin filtro y afirma «200» para todas.
        // (Ajuste del supuesto de API: la traza se añade con CalibrationDocument.WithFpgaTrace, que es lo que hace
        // «Iniciar»; antes la prueba sustituía la lista a mano, sin la marca HasUnrecordedFpgaRows.)
        CalibrationDocument draft = await LoadVersion30DraftAsync();
        CalibrationDocument resumed = draft.WithFpgaTrace(FpgaMeasurementTrace.From(FpgaCounterSettings.Default));

        string[] lines = await RawCsvLinesAsync(resumed, CountersNow, "reanudado.csv");

        Assert.DoesNotContain("Filtro de ruido del FPGA, patrón [ns];200", lines);
        Assert.True(resumed.HasUnrecordedFpgaRows);
        Assert.Contains($"Filtro de ruido del FPGA, patrón [ns];\"{SeriesTableLayout.MixedNotRecordedText}; 200\"", lines);
    }

    [Fact]
    public async Task Version30Draft_ResumedInV31_MixedMarkSurvivesSavingAndReloadingTheDraft()
    {
        // Arrange: «Iniciar» en un borrador v3.0 reanudado y la app se cierra; al volver se reanuda otra vez
        CalibrationDocument resumed = (await LoadVersion30DraftAsync()).WithFpgaTrace(FpgaMeasurementTrace.From(FpgaCounterSettings.Default));
        using var store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = Path.Combine(_directory, "datos") })), NullLogger<SeriesDraftFileStore>.Instance);

        // Act
        await store.SaveAsync(resumed);
        CalibrationDocument reloaded = (await store.LoadAsync())!;

        // Assert: la marca no se pierde, así que una segunda traza tampoco se atribuye a las filas de la v3.0
        Assert.True(reloaded.HasUnrecordedFpgaRows);
        Assert.True(reloaded.WithFpgaTrace(FpgaMeasurementTrace.From(FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = -16 })).HasUnrecordedFpgaRows);
    }

    [Fact]
    public async Task WithFpgaTrace_NoFpgaRowsMeasuredYet_IsNotMixed_AndDoesNotRepeatTheSameTrace()
    {
        // Arrange: el mismo borrador sin filas medidas (calibración nueva de la v3.1)
        CalibrationDocument draft = await LoadVersion30DraftAsync();
        CalibrationDocument fresh = draft with { Points = [draft.Points[0] with { Rows = [] }] };
        FpgaMeasurementTrace trace = FpgaMeasurementTrace.From(FpgaCounterSettings.Default);

        // Act
        CalibrationDocument traced = fresh.WithFpgaTrace(trace).WithFpgaTrace(trace);

        // Assert
        Assert.False(traced.HasUnrecordedFpgaRows);
        Assert.Single(traced.FpgaConfigurations);
    }

    [Fact]
    public async Task Version30Draft_SeriesAndResultsWorkbooks_AreValidOpenXml_AndSayNotRecorded()
    {
        // Arrange
        CalibrationDocument draft = await LoadVersion30DraftAsync();
        string series = Path.Combine(_directory, "serie.xlsx");
        string results = Path.Combine(_directory, "resultados.xlsx");
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, draft.Settings.Method, new DateTime(2026, 12, 1));
        IReadOnlyList<CounterCalculation> calculations = new CalibrationCalculator().CalculateAllCounters(draft, inputs, library);
        CounterComparisonReport comparison = CounterComparison.Build(draft, calculations);

        // Act
        await new CalibrationFileExporter().ExportSeriesAsync(draft, Header, CountersNow, series);
        await new CalibrationFileExporter().ExportResultsAsync(new CalibrationResultsExport(draft, Header, CountersNow, inputs, calculations, comparison), results);

        // Assert
        foreach (string path in new[] { series, results })
        {
            using SpreadsheetDocument document = SpreadsheetDocument.Open(path, false);
            List<ValidationErrorInfo> errors = [.. new OpenXmlValidator(FileFormatVersions.Office2010).Validate(document)];
            Assert.True(errors.Count == 0, path + ": " + string.Join(Environment.NewLine, errors.Select(error => $"{error.Path?.XPath}: {error.Description}")));
            string text = string.Concat(document.WorkbookPart!.SharedStringTablePart?.SharedStringTable.InnerText ?? string.Empty,
                string.Concat(document.WorkbookPart.WorksheetParts.Select(part => part.Worksheet.InnerText)));
            Assert.Contains(SeriesTableLayout.NotRecordedText, text, StringComparison.Ordinal);
        }
    }

    // ---------------- Filtro en ns por cultura (QA6-003) ----------------

    [Theory]
    [InlineData("es-ES", "1.000", 100)]
    [InlineData("es-ES", "2.550", 255)]
    [InlineData("es-BO", "1.000", 100)]
    [InlineData("es-BO", "2.550 ns", 255)]
    [InlineData("en-US", "1,000", 100)]
    [InlineData("en-US", "1000", 100)]
    [InlineData("es-ES", "204,9", 20)]
    [InlineData("en-US", "204.9", 20)]
    [InlineData("es-ES", "0", 0)]
    [InlineData("es-ES", "0,0", 0)]
    [InlineData("es-ES", " 200 ns ", 20)]
    public void TryParseNanoseconds_ByCulture_ReadsWhatTheUserMeant(string culture, string text, int cycles)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

        bool ok = FpgaNoiseFilter.TryParseNanoseconds(text, out int parsed, out string? error);

        Assert.True(ok, error);
        Assert.Equal(cycles, parsed);
    }

    [Theory]
    [InlineData("es-ES", "1,000")]
    [InlineData("es-BO", "2,550")]
    [InlineData("en-US", "1.000")]
    [InlineData("es-ES", "0,5")]
    [InlineData("en-US", "9.99")]
    [InlineData("es-ES", "2.551")]
    [InlineData("es-ES", "1.000.000")]
    [InlineData("es-ES", "2.550,0")]
    [InlineData("es-ES", "-10")]
    [InlineData("es-ES", "1e3")]
    [InlineData("es-ES", "")]
    public void TryParseNanoseconds_AmbiguousOrOutOfRange_IsRejected_AndTheMessageHasNoThousandsSeparator(string culture, string text)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);

        bool ok = FpgaNoiseFilter.TryParseNanoseconds(text, out _, out string? error);

        Assert.False(ok);
        Assert.NotNull(error);

        // El mensaje puede repetir lo escrito («2,550» es ambiguo…), pero el límite que enseña va sin separador de miles.
        string advice = error.Replace("«" + text.Trim() + "»", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain("2.550", advice, StringComparison.Ordinal);
        Assert.DoesNotContain("2,550", advice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(15, 2)]
    [InlineData(25, 2)]
    [InlineData(205, 20)]
    [InlineData(215, 22)]
    [InlineData(2545, 254)]
    [InlineData(2555, 255)]
    public void ToCycles_RoundsHalfToEven_LikeTheFirmwareGuide(double nanoseconds, int cycles) =>
        Assert.Equal(cycles, FpgaNoiseFilter.CyclesFromNanoseconds(nanoseconds));

    // ---------------- COM11 ----------------

    [Theory]
    [InlineData("COM11")]
    [InlineData("com11")]
    [InlineData(" COM11 ")]
    [InlineData(@"\\.\COM11")]
    public async Task Com11_NeverOpened_IncludingRestoreAndTwoPassFilterTest(string port)
    {
        // Arrange
        using var rig = new FpgaTestRig();

        // Act
        await Assert.ThrowsAnyAsync<Exception>(() => rig.Client.ConnectAsync(port, FpgaCounterSettings.Default));
        FpgaRestoreOutcome restore = await new FpgaBoardRestorer(rig.Client).RestoreAsync(FpgaCounterSettings.Default, clearGateFirst: true);
        await Assert.ThrowsAsync<InstrumentException>(() => new FpgaFilterTestRunner(rig.Client).RunAsync(TimeSpan.FromSeconds(1), null, CancellationToken.None));

        // Assert
        Assert.False(restore.Verified);
        Assert.Equal(0, rig.Factory.OpenAttempts);
        Assert.Null(rig.Factory.LastOpened);
        Assert.False(rig.Client.IsGateOpen);
    }

    private async Task<CalibrationDocument> LoadVersion30DraftAsync()
    {
        string data = Path.Combine(_directory, "datos");
        using var store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = data })), NullLogger<SeriesDraftFileStore>.Instance);
        Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
        await File.WriteAllTextAsync(store.FilePath, Version30Draft);
        return (await store.LoadAsync()) ?? throw new InvalidOperationException("El borrador de la v3.0 no se cargó.");
    }

    private async Task<string[]> RawCsvLinesAsync(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters, string name)
    {
        string path = Path.Combine(_directory, name);
        await new CalibrationFileExporter().ExportSeriesAsync(calibration, Header, counters, path);
        return (await File.ReadAllTextAsync(path, Encoding.UTF8)).Split("\r\n");
    }
}
