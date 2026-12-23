using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.Wizard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Migración del borrador: los archivos de <c>Fixtures</c> se generaron con el código anterior a los varios puntos de
/// caudal (formato 1, una sola serie), con el mismo camino que usa la app (página 1 → <see cref="SeriesDraftFileStore"/>).
/// Deben cargarse íntegros como «Punto 1» y conservarse tal cual en una copia la primera vez que se guarda encima.
/// </summary>
public sealed class SeriesDraftMigrationTests : IDisposable
{
    private const string InProgressFixture = "serie-borrador-v1-en-curso.json";
    private const string FinishedFixture = "serie-borrador-v1-terminada.json";

    private static readonly JsonSerializerOptions LegacyOptions = new() { Converters = { new JsonStringEnumConverter() } };
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private readonly SeriesDraftFileStore _store;

    public SeriesDraftMigrationTests()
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

    [Fact]
    public async Task Load_RealVersion1DraftInProgress_BecomesPointOneWithEveryRowAndManualValue()
    {
        // Arrange
        SeriesDocument legacy = await InstallFixtureAsync(InProgressFixture);

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.NotNull(loaded);
        Assert.Equal(CalibrationDocument.CurrentVersion, loaded!.Version);
        Assert.Equal(legacy.Settings, loaded.Settings);
        FlowPointDocument point = Assert.Single(loaded.Points);
        Assert.Equal(998.23, point.ReferenceDensity);
        Assert.False(point.IsFinished);
        Assert.Equal(5, point.Rows.Count);

        // Filas medidas: idénticas campo a campo (pulsos, tiempo real, frecuencias, cálculos y T/P escritas a mano).
        Assert.Equal(legacy.Rows[0], point.Rows[0].ToSeriesRow(CounterKind.Fca3100));
        Assert.Equal(legacy.Rows[1], point.Rows[1].ToSeriesRow(CounterKind.Fca3100));
        Assert.Null(point.Rows[1].UnderTestPressureKilopascal);

        // La fila inválida (falla de cable) vuelve a quedar pendiente, como hacía el formato 1 al recuperar.
        Assert.Equal(SeriesRowStatus.Invalid, legacy.Rows[2].Status);
        Assert.Equal(SeriesRowStatus.Pending, point.Rows[2].Fca().Status);
        Assert.Null(point.Rows[2].Fca().Note);
        Assert.Equal([1, 2, 3, 4, 5], point.Rows.Select(row => row.Number));
    }

    [Fact]
    public async Task Load_RealVersion1FinishedDraft_KeepsTheFinishedSeries()
    {
        // Arrange
        SeriesDocument legacy = await InstallFixtureAsync(FinishedFixture);

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        FlowPointDocument point = Assert.Single(loaded!.Points);
        Assert.True(point.IsFinished);
        Assert.Equal(legacy.Rows, point.Rows.Select(row => row.Fca()));
        Assert.Equal(4, point.CompletedRows.Count());
        Assert.Empty(CalibrationCompletionValidator.Validate(loaded));
    }

    [Fact]
    public async Task Save_AfterMigrating_KeepsAnIntactCopyOfTheVersion1File_AndWritesVersion2()
    {
        // Arrange
        await InstallFixtureAsync(InProgressFixture);
        byte[] original = await File.ReadAllBytesAsync(_store.FilePath);
        CalibrationDocument loaded = (await _store.LoadAsync())!;

        // Act
        await _store.SaveAsync(loaded);

        // Assert
        Assert.Equal(original, await File.ReadAllBytesAsync(_store.LegacyBackupPath));
        JsonNode saved = JsonNode.Parse(await File.ReadAllTextAsync(_store.FilePath))!;
        Assert.Equal(CalibrationDocument.CurrentVersion, saved["Version"]!.GetValue<int>());
        CalibrationDocument reloaded = (await _store.LoadAsync())!;
        Assert.Equal(loaded.Settings, reloaded.Settings);
        Assert.Equal(loaded.Points[0].Rows, reloaded.Points[0].Rows);
        Assert.Equal(loaded.Points[0].ReferenceDensity, reloaded.Points[0].ReferenceDensity);
    }

    [Fact]
    public async Task Save_Twice_DoesNotOverwriteTheVersion1Copy()
    {
        // Arrange
        await InstallFixtureAsync(InProgressFixture);
        byte[] original = await File.ReadAllBytesAsync(_store.FilePath);
        CalibrationDocument loaded = (await _store.LoadAsync())!;
        await _store.SaveAsync(loaded);

        // Act
        await _store.SaveAsync(loaded with { Points = [loaded.Points[0] with { ReferenceDensity = 997 }] });

        // Assert
        Assert.Equal(original, await File.ReadAllBytesAsync(_store.LegacyBackupPath));
    }

    [Fact]
    public async Task PageLoad_WithRealVersion1Draft_RestoresTheTableTheUserWasMeasuring()
    {
        // Arrange: la página 1 recibe lo que lee el almacén real.
        await InstallFixtureAsync(InProgressFixture);
        using var context = new WizardTestContext();
        CalibrationDocument? fromDisk = await _store.LoadAsync();
        context.DraftStore.LoadAsync(default).ReturnsForAnyArgs(fromDisk);

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        FlowPointViewModel point = Assert.Single(context.Page.Points);
        Assert.Same(point, context.Page.SelectedPoint);
        Assert.Equal(CalibrationMethod.MassVolume, context.Page.Method);
        Assert.Equal("998,23", context.Page.ReferenceDensityText.Replace('.', ','));
        Assert.Equal(5, context.Page.Rows.Count);
        Assert.Equal(2, context.Page.CompletedCount);
        Assert.Equal(301_234, context.Page.Rows[0].ReferencePulses);
        Assert.Equal("18,4", context.Page.Rows[0].ReferenceTemperatureText.Replace('.', ','));
        Assert.Equal("148,9", context.Page.Rows[0].UnderTestPressureText.Replace('.', ','));
        Assert.Equal(string.Empty, context.Page.Rows[1].UnderTestPressureText);
        Assert.False(context.Page.CanEditSettings);
        Assert.True(context.Page.StartCommand.CanExecute(null));
        Assert.Contains("Se recuperó", context.Page.InfoText, StringComparison.Ordinal);

        // Lo que la página volvería a guardar es exactamente lo recuperado.
        Assert.Equal(fromDisk!.Points[0].Rows, context.Page.CurrentDocument!.Points[0].Rows);
    }

    [Fact]
    public async Task Load_DraftFromANewerVersion_IsIgnoredAndLeftUntouched()
    {
        // Arrange
        string json = """{ "Version": 3, "Settings": { "Method": "VolumeVolume", "ReferenceKFactor": 1, "UnderTestKFactor": 1, "GateSeconds": 1, "RowCount": 1 }, "Points": [] }""";
        await File.WriteAllTextAsync(_store.FilePath, json);

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.Null(loaded);
        Assert.Equal(json, await File.ReadAllTextAsync(_store.FilePath));
    }

    [Fact]
    public async Task SaveThenLoad_Version2WithThreePoints_KeepsDensityAndAmbientPerPoint()
    {
        // Arrange
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 2);
        var calibration = new CalibrationDocument(
            series.Settings,
            [
                FlowPointDocument.FromSeriesRows(series.Rows, true, 998.1, new AmbientReading(18, 50, 654), new AmbientReading(18.5, 49, 653.8)),
                FlowPointDocument.FromSeriesRows(series.Rows, true, 998.3),
                FlowPointDocument.FromSeriesRows([SeriesTestData.PendingRow(1), SeriesTestData.PendingRow(2)], false),
            ]);

        // Act
        await _store.SaveAsync(calibration);
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.NotNull(loaded);
        Assert.Equal(3, loaded!.Points.Count);
        Assert.Equal([998.1, 998.3, (double?)null], loaded.Points.Select(point => point.ReferenceDensity));
        Assert.Equal(new AmbientReading(18, 50, 654), loaded.Points[0].AmbientInitial);
        Assert.Equal(new AmbientReading(18.5, 49, 653.8), loaded.Points[0].AmbientFinal);
        Assert.Null(loaded.Points[1].AmbientInitial);
        Assert.False(loaded.Points[2].IsFinished);
        Assert.False(File.Exists(_store.LegacyBackupPath));
    }

    [Fact]
    public async Task Load_Version2WithMoreThanTenPoints_IsRejected()
    {
        // Arrange
        SeriesDocument series = SeriesTestData.Completed(rows: 1);
        var calibration = new CalibrationDocument(series.Settings, Enumerable.Range(0, 11).Select(_ => FlowPointDocument.FromSeriesRows(series.Rows, true)).ToList());
        await _store.SaveAsync(calibration);

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.Null(loaded);
    }

    private async Task<SeriesDocument> InstallFixtureAsync(string name)
    {
        string source = Path.Combine(AppContext.BaseDirectory, "Series", "Fixtures", name);
        File.Copy(source, _store.FilePath, overwrite: true);
        return JsonSerializer.Deserialize<SeriesDocument>(await File.ReadAllTextAsync(source), LegacyOptions)!;
    }
}
