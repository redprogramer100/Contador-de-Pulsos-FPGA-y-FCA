using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Series;

/// <summary>Borrador de la serie: densidad del patrón como dato de la serie y compatibilidad con los borradores antiguos.</summary>
public sealed class SeriesDraftFileStoreTests : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private readonly SeriesDraftFileStore _store;

    public SeriesDraftFileStoreTests()
    {
        _store = new SeriesDraftFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<SeriesDraftFileStore>.Instance);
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
    public async Task SaveThenLoad_KeepsMethodAndSeriesDensity()
    {
        CalibrationDocument draft = CalibrationDocument.FromSeries(SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 2));

        await _store.SaveAsync(draft);
        CalibrationDocument? loaded = await _store.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Equal(CalibrationMethod.MassVolume, loaded!.Settings.Method);
        Assert.Equal(SeriesTestData.ReferenceDensity, loaded.Points[0].ReferenceDensity);
    }

    [Fact]
    public async Task Load_OldDraftWithDensityPerRow_UsesTheFirstValidOne()
    {
        // Arrange: formato anterior, con "ReferenceDensity" en cada fila (la primera no válida) y no en la serie.
        SeriesDocument draft = SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 3) with { ReferenceDensity = null };
        JsonNode root = JsonSerializer.SerializeToNode(draft, JsonOptions)!;
        root.AsObject().Remove(nameof(SeriesDocument.ReferenceDensity));
        JsonArray rows = root[nameof(SeriesDocument.Rows)]!.AsArray();
        rows[0]!["ReferenceDensity"] = 12.0;
        rows[1]!["ReferenceDensity"] = 998.05;
        rows[2]!["ReferenceDensity"] = 997.9;
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, root.ToJsonString(JsonOptions));

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.NotNull(loaded);
        Assert.Equal(998.05, loaded!.Points[0].ReferenceDensity);
        Assert.Equal(3, loaded.Points[0].CompletedRows.Count());
    }

    [Fact]
    public async Task Load_OldDraftWithoutAnyDensity_LeavesItEmpty()
    {
        SeriesDocument draft = SeriesTestData.Completed(CalibrationMethod.VolumeVolume, rows: 2);
        JsonNode root = JsonSerializer.SerializeToNode(draft, JsonOptions)!;
        root.AsObject().Remove(nameof(SeriesDocument.ReferenceDensity));
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, root.ToJsonString(JsonOptions));

        CalibrationDocument? loaded = await _store.LoadAsync();

        Assert.NotNull(loaded);
        Assert.Null(loaded!.Points[0].ReferenceDensity);
        Assert.Equal(CalibrationMethod.VolumeVolume, loaded.Settings.Method);
    }
}
