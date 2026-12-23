using System.Text.Json.Nodes;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Borrador formato 3 (dos contadores, ADR 0012): migración desde el formato 2 con un archivo real generado con el código
/// anterior (<c>Fixtures/serie-borrador-v2-dos-puntos.json</c>, antes de tocar nada), copia intacta del archivo de formato 2,
/// ida y vuelta con «Ambos» y cuarentena de borradores de formato 3 incoherentes.
/// </summary>
public sealed class DraftFormat3Tests : IDisposable
{
    private const string Version2Fixture = "serie-borrador-v2-dos-puntos.json";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private readonly SeriesDraftFileStore _store;

    public DraftFormat3Tests()
    {
        _store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<SeriesDraftFileStore>.Instance);
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    // ---------- Migración 2 → 3 (archivo real) ----------

    [Fact]
    public async Task Load_RealVersion2Draft_EveryFieldSurvives_AsFca3100Readings()
    {
        // Arrange
        File.Copy(FixturePath(Version2Fixture), _store.FilePath);

        // Act
        CalibrationDocument loaded = (await _store.LoadAsync())!;

        // Assert: configuración y contador
        Assert.Equal(CalibrationDocument.CurrentVersion, loaded.Version);
        Assert.Equal(CounterSelection.Fca3100, loaded.Counters);
        Assert.Equal(new SeriesSettings(CalibrationMethod.MassVolume, 1000.5, 100.25, 120, 3), loaded.Settings);
        Assert.Equal(2, loaded.Points.Count);

        // Punto 1 (terminado): las tres filas, campo a campo.
        FlowPointDocument first = loaded.Points[0];
        Assert.True(first.IsFinished);
        Assert.Equal(998.23, first.ReferenceDensity);
        Assert.Equal(new AmbientReading(21.3, 45.2, 652.4), first.AmbientInitial);
        Assert.Equal(new AmbientReading(21.8, 44.1, 652), first.AmbientFinal);
        AssertRow(first.Rows[0], 1, 301_234, 30_215, 120.0031, 2510.283, 251.79, 18.4, 18.6, 152.3, 148.9);
        AssertRow(first.Rows[1], 2, 301_198, 30_207, 119.9987, 2509.9, 251.7, 18.5, 18.6, 152.1, null);
        AssertRow(first.Rows[2], 3, 301_260, 30_219, 120.0012, 2510.5, 251.82, 18.5, 18.7, 152, 148.7);
        Assert.All(first.Rows, row => Assert.Null(row.StartSkewMilliseconds));
        Assert.Equal(150.53784024122606, first.Rows[0].Fca().Computed!.ReferenceFlowPerMinute, 12);

        // Punto 2 (en curso): una completa, la inválida vuelve a pendiente, la tercera pendiente.
        FlowPointDocument second = loaded.Points[1];
        Assert.False(second.IsFinished);
        Assert.Equal(998.19, second.ReferenceDensity);
        Assert.Null(second.AmbientInitial);
        Assert.Null(second.AmbientFinal);
        AssertRow(second.Rows[0], 1, 452_010, 45_330, 120.0008, 3766.7, 377.75, 19.1, 19.2, 210, 205.5);
        Assert.Equal(SeriesRowStatus.Pending, second.Rows[1].Fca().Status);
        Assert.Equal(SeriesRowStatus.Pending, second.Rows[2].Fca().Status);
        Assert.Equal([1, 2, 3], second.Rows.Select(row => row.Number));
    }

    [Fact]
    public async Task Load_RealVersion2Draft_CalculatesExactlyAsTheProjectedSeries()
    {
        // Arrange
        File.Copy(FixturePath(Version2Fixture), _store.FilePath);
        CalibrationDocument loaded = (await _store.LoadAsync())!;

        // Act
        SeriesDocument projected = loaded.PointSeries(0, CounterKind.Fca3100);

        // Assert: la proyección que recibe el motor es la serie de siempre.
        Assert.Equal(3, projected.CompletedRows.Count());
        Assert.Equal(998.23, projected.ReferenceDensity);
        Assert.Equal(loaded.Points[0].CompletedRows, projected.CompletedRows);
    }

    [Fact]
    public async Task Save_OverVersion2Draft_KeepsAnIntactCopy_AndWritesVersion3()
    {
        // Arrange
        File.Copy(FixturePath(Version2Fixture), _store.FilePath);
        byte[] original = await File.ReadAllBytesAsync(_store.FilePath);
        CalibrationDocument loaded = (await _store.LoadAsync())!;

        // Act
        await _store.SaveAsync(loaded);

        // Assert
        Assert.True(File.Exists(_store.Version2BackupPath));
        Assert.Equal(original, await File.ReadAllBytesAsync(_store.Version2BackupPath));
        JsonNode saved = JsonNode.Parse(await File.ReadAllTextAsync(_store.FilePath))!;
        Assert.Equal(3, saved["Version"]!.GetValue<int>());
        CalibrationDocument reloaded = (await _store.LoadAsync())!;
        Assert.Equal(loaded.Points[0].Rows, reloaded.Points[0].Rows);
        Assert.Equal(loaded.Points[1].Rows, reloaded.Points[1].Rows);
    }

    // ---------- Formato 3 con «Ambos» ----------

    [Fact]
    public async Task SaveThenLoad_Both_KeepsBothReadingsPpmAndStartSkew()
    {
        // Arrange
        CalibrationDocument both = SeriesTestData.Both(points: 2, rows: 3);
        PointRow nonSimultaneous = both.Points[1].Rows[2] with { StartSkewMilliseconds = null };
        both = both with { Points = [both.Points[0], both.Points[1] with { Rows = [both.Points[1].Rows[0], both.Points[1].Rows[1], nonSimultaneous] }] };
        both = both with
        {
            Points = [both.Points[0] with { Rows = [.. both.Points[0].Rows.Select(row => row with { Readings = [row.Readings[0], SeriesTestData.Reading(CounterKind.Fpga, 30_003, 30_093, ppm: -16)] })] }, both.Points[1]],
        };

        // Act
        await _store.SaveAsync(both);
        CalibrationDocument reloaded = (await _store.LoadAsync())!;

        // Assert
        Assert.Equal(CounterSelection.Both, reloaded.Counters);
        Assert.Equal(both.Points[0].Rows, reloaded.Points[0].Rows);
        Assert.Equal(both.Points[1].Rows, reloaded.Points[1].Rows);
        Assert.Equal(-16, reloaded.Points[0].Rows[0].ReadingFor(CounterKind.Fpga)!.TimeBaseCorrectionPpm);
        Assert.Equal(3, reloaded.Points[0].Rows[0].StartSkewMilliseconds);
        Assert.Null(reloaded.Points[1].Rows[2].StartSkewMilliseconds);
    }

    [Fact]
    public async Task Load_Both_RowWithOnlyOneReading_GetsThePendingOneBack()
    {
        // Arrange: una fila con solo la lectura del FCA3100 (el FPGA falló y no se repitió).
        CalibrationDocument both = SeriesTestData.Both(points: 1, rows: 2);
        await _store.SaveAsync(both);
        JsonNode json = JsonNode.Parse(await File.ReadAllTextAsync(_store.FilePath))!;
        json["Points"]![0]!["Rows"]![1]!["Readings"]!.AsArray().RemoveAt(1);
        json["Points"]![0]!["Rows"]![1]!["StartSkewMilliseconds"] = 2.5;
        await File.WriteAllTextAsync(_store.FilePath, json.ToJsonString());

        // Act
        CalibrationDocument loaded = (await _store.LoadAsync())!;

        // Assert: la lectura que falta vuelve como pendiente y la fila deja de ser simultánea.
        PointRow row = loaded.Points[0].Rows[1];
        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], row.Readings.Select(reading => reading.Counter));
        Assert.True(row.ReadingFor(CounterKind.Fca3100)!.IsCompleted);
        Assert.Equal(SeriesRowStatus.Pending, row.ReadingFor(CounterKind.Fpga)!.Status);
        Assert.Null(row.StartSkewMilliseconds);
    }

    [Theory]
    [InlineData("counter-outside-selection")]
    [InlineData("duplicated-counter")]
    [InlineData("ppm-out-of-range")]
    [InlineData("unknown-selection")]
    [InlineData("completed-without-computation")]
    public async Task Open_IncoherentVersion3Draft_IsQuarantinedAndNotOverwritten(string damage)
    {
        // Arrange
        await _store.SaveAsync(damage == "counter-outside-selection" ? SeriesTestData.Both(points: 1, rows: 2) with { Counters = CounterSelection.Fca3100 } : SeriesTestData.Both(points: 1, rows: 2));
        JsonNode json = JsonNode.Parse(await File.ReadAllTextAsync(_store.FilePath))!;
        JsonArray readings = json["Points"]![0]!["Rows"]![0]!["Readings"]!.AsArray();
        switch (damage)
        {
            case "duplicated-counter":
                readings[1]!["Counter"] = readings[0]!["Counter"]!.GetValue<string>();
                break;
            case "ppm-out-of-range":
                readings[1]!["TimeBaseCorrectionPpm"] = 5000;
                break;
            case "unknown-selection":
                json["Counters"] = 99;
                break;
            case "completed-without-computation":
                readings[0]!["Computed"] = null;
                break;
        }

        string text = json.ToJsonString();
        await File.WriteAllTextAsync(_store.FilePath, text);

        // Act
        SeriesDraftOpenResult opened = await _store.OpenAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.Unreadable, opened.Status);
        Assert.Null(opened.Draft);
        Assert.StartsWith(SeriesDraftFileStore.UnreadablePrefix, opened.CopyFileName, StringComparison.Ordinal);
        Assert.Equal(text, await File.ReadAllTextAsync(_store.FilePath));
    }

    private static void AssertRow(PointRow row, int number, long referencePulses, long underTestPulses, double gate, double referenceHz, double underTestHz, double? tRef, double? tIbp, double? pRef, double? pIbp)
    {
        CounterReading reading = Assert.Single(row.Readings);
        Assert.Equal(CounterKind.Fca3100, reading.Counter);
        Assert.Equal(number, row.Number);
        Assert.Equal(SeriesRowStatus.Completed, reading.Status);
        Assert.Equal(referencePulses, reading.ReferencePulses);
        Assert.Equal(underTestPulses, reading.UnderTestPulses);
        Assert.Equal(gate, reading.GateSeconds);
        Assert.Equal(gate, reading.RawGateSeconds);
        Assert.Equal(0, reading.TimeBaseCorrectionPpm);
        Assert.Equal(referenceHz, reading.ReferenceFrequencyHz);
        Assert.Equal(underTestHz, reading.UnderTestFrequencyHz);
        Assert.NotNull(reading.Computed);
        Assert.Null(reading.Note);
        Assert.Equal(tRef, row.ReferenceTemperatureCelsius);
        Assert.Equal(tIbp, row.UnderTestTemperatureCelsius);
        Assert.Equal(pRef, row.ReferencePressureKilopascal);
        Assert.Equal(pIbp, row.UnderTestPressureKilopascal);
    }

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Series", "Fixtures", name);
}
