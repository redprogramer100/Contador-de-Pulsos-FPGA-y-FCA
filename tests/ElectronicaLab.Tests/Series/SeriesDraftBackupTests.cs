using System.Text.Json.Nodes;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Copias del borrador: copia automática con fecha al abrir la app y al empezar un punto nuevo (rotación de 20), copia del
/// formato 1 sin sobrescribir otra distinta (QA3-001), cuarentena de un borrador dañado o de una versión más nueva antes de
/// escribir encima (QA3-002, QA3-010). Todo en carpetas temporales propias.
/// </summary>
public sealed class SeriesDraftBackupTests : IDisposable
{
    private const string InProgressFixture = "serie-borrador-v1-en-curso.json";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 11, 24, 10, 15, 0, TimeSpan.Zero));
    private readonly SeriesDraftFileStore _store;

    public SeriesDraftBackupTests()
    {
        Directory.CreateDirectory(_directory);
        _store = new SeriesDraftFileStore(
            new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })),
            NullLogger<SeriesDraftFileStore>.Instance,
            _clock);
    }

    public void Dispose()
    {
        _store.Dispose();
        if (Directory.Exists(_directory))
        {
            foreach (string file in Directory.GetFiles(_directory, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_directory, recursive: true);
        }
    }

    // ---------------------------------------------------------------- Copia automática (respaldo aprobado por el usuario)

    [Fact]
    public async Task Open_WithADraft_MakesADatedCopyInTheBackupFolder_WithoutTouchingTheDraft()
    {
        // Arrange
        await _store.SaveAsync(Calibration(rows: 2));
        byte[] before = await File.ReadAllBytesAsync(_store.FilePath);

        // Act
        SeriesDraftOpenResult opened = await _store.OpenAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.Loaded, opened.Status);
        Assert.NotNull(opened.Draft);
        Assert.Equal("serie-borrador-20261124-101500-000.json", opened.CopyFileName);
        Assert.Equal(before, await File.ReadAllBytesAsync(Path.Combine(_store.BackupDirectory, opened.CopyFileName!)));
        Assert.Equal(before, await File.ReadAllBytesAsync(_store.FilePath));
    }

    [Fact]
    public async Task Open_Version1Draft_CopiesItBeforeMigrating_AndLeavesTheOriginalAsItWas()
    {
        // Arrange: borrador real del formato 1 (lo que hay en el equipo del usuario).
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        byte[] original = await File.ReadAllBytesAsync(_store.FilePath);

        // Act
        SeriesDraftOpenResult opened = await _store.OpenAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.Loaded, opened.Status);
        Assert.Single(opened.Draft!.Points);
        Assert.Equal(original, await File.ReadAllBytesAsync(Path.Combine(_store.BackupDirectory, opened.CopyFileName!)));
        Assert.Equal(original, await File.ReadAllBytesAsync(_store.FilePath));
    }

    [Fact]
    public async Task Open_TwiceWithoutChanges_DoesNotRepeatTheCopy()
    {
        // Arrange
        await _store.SaveAsync(Calibration(rows: 2));
        SeriesDraftOpenResult first = await _store.OpenAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));

        // Act
        SeriesDraftOpenResult second = await _store.OpenAsync();

        // Assert
        Assert.Equal(first.CopyFileName, second.CopyFileName);
        Assert.Single(Directory.GetFiles(_store.BackupDirectory, SeriesDraftFileStore.BackupPrefix + "*"));
    }

    [Fact]
    public async Task Open_WithoutDraft_ReturnsNoneAndCreatesNothing()
    {
        // Act
        SeriesDraftOpenResult opened = await _store.OpenAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.None, opened.Status);
        Assert.False(Directory.Exists(_store.BackupDirectory));
    }

    [Fact]
    public async Task BackUp_WithoutDraft_ReturnsNull()
    {
        Assert.Null(await _store.BackUpAsync());
    }

    [Fact]
    public async Task BackUp_ManyTimes_KeepsOnlyTheNewestTwenty()
    {
        // Arrange / Act: 25 copias de borradores distintos.
        var names = new List<string>();
        for (int index = 1; index <= ISeriesDraftStore.MaxBackups + 5; index++)
        {
            await _store.SaveAsync(Calibration(rows: 1 + (index % 3), density: 990 + index));
            names.Add((await _store.BackUpAsync())!);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        // Assert
        string[] kept = Directory.GetFiles(_store.BackupDirectory, SeriesDraftFileStore.BackupPrefix + "*").Select(Path.GetFileName).ToArray()!;
        Assert.Equal(ISeriesDraftStore.MaxBackups, kept.Length);
        Assert.Equal(names.Skip(5).Order(StringComparer.Ordinal), kept.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task BackUp_TwiceInTheSameMillisecond_KeepsBothAndTreatsTheSecondAsTheNewest()
    {
        // Arrange: el reloj no avanza entre las dos copias.
        await _store.SaveAsync(Calibration(rows: 1));
        string first = (await _store.BackUpAsync())!;
        await _store.SaveAsync(Calibration(rows: 2));

        // Act
        string second = (await _store.BackUpAsync())!;
        string again = (await _store.BackUpAsync())!;

        // Assert: nombres distintos y la tercera llamada reconoce la segunda como la última (no la duplica).
        Assert.NotEqual(first, second);
        Assert.Equal(second, again);
        Assert.Equal(2, Directory.GetFiles(_store.BackupDirectory, SeriesDraftFileStore.BackupPrefix + "*").Length);
    }

    [Fact]
    public async Task BackUp_OldReadOnlyCopies_AreStillRotated()
    {
        // Arrange: 20 copias de solo lectura (p. ej. traídas de un USB).
        for (int index = 1; index <= ISeriesDraftStore.MaxBackups; index++)
        {
            await _store.SaveAsync(Calibration(rows: 1, density: 990 + index));
            await _store.BackUpAsync();
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        foreach (string file in Directory.GetFiles(_store.BackupDirectory))
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        await _store.SaveAsync(Calibration(rows: 3));

        // Act
        await _store.BackUpAsync();

        // Assert
        Assert.Equal(ISeriesDraftStore.MaxBackups, Directory.GetFiles(_store.BackupDirectory, SeriesDraftFileStore.BackupPrefix + "*").Length);
    }

    // ---------------------------------------------------------------- Borrador dañado o de una versión más nueva

    [Theory]
    [InlineData("{ \"Settings\": ")]
    [InlineData("no es JSON")]
    [InlineData("""{ "Version": "dos" }""")]
    public async Task Open_UnreadableDraft_IsQuarantinedOnce_AndLeftUntouched(string content)
    {
        // Arrange
        await File.WriteAllTextAsync(_store.FilePath, content);

        // Act
        SeriesDraftOpenResult first = await _store.OpenAsync();
        SeriesDraftOpenResult second = await _store.OpenAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.Unreadable, first.Status);
        Assert.Null(first.Draft);
        Assert.StartsWith(SeriesDraftFileStore.UnreadablePrefix, first.CopyFileName, StringComparison.Ordinal);
        Assert.Equal(first.CopyFileName, second.CopyFileName);
        Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(_store.BackupDirectory, first.CopyFileName!)));
        Assert.Equal(content, await File.ReadAllTextAsync(_store.FilePath));
    }

    [Fact]
    public async Task Open_DraftFromANewerVersion_IsReportedAndQuarantined()
    {
        // Arrange
        string json = """{ "Version": 4, "Algo": "nuevo" }""";
        await File.WriteAllTextAsync(_store.FilePath, json);

        // Act
        SeriesDraftOpenResult opened = await _store.OpenAsync();

        // Assert
        Assert.Equal(SeriesDraftOpenStatus.NewerVersion, opened.Status);
        Assert.StartsWith(SeriesDraftFileStore.NewerVersionPrefix, opened.CopyFileName, StringComparison.Ordinal);
        Assert.Equal(json, await File.ReadAllTextAsync(_store.FilePath));
    }

    [Fact]
    public async Task Save_OverADraftFromANewerVersion_KeepsACopyFirst()
    {
        // Arrange (QA3-010: ignorarlo y escribir encima lo destruía sin copia)
        string json = """{ "Version": 4, "Algo": "nuevo" }""";
        await File.WriteAllTextAsync(_store.FilePath, json);
        Assert.Null(await _store.LoadAsync());

        // Act
        await _store.SaveAsync(Calibration(rows: 1));

        // Assert
        string copy = Assert.Single(Directory.GetFiles(_store.BackupDirectory, SeriesDraftFileStore.NewerVersionPrefix + "*"));
        Assert.Equal(json, await File.ReadAllTextAsync(copy));
        Assert.NotNull(await _store.LoadAsync());
    }

    [Fact]
    public async Task Save_WhenTheQuarantineCopyCannotBeMade_DoesNotOverwriteTheDamagedDraft()
    {
        // Arrange: un archivo con el nombre de la carpeta de respaldos impide crearla.
        const string damaged = "{ \"Settings\": ";
        await File.WriteAllTextAsync(_store.FilePath, damaged);
        await File.WriteAllTextAsync(_store.BackupDirectory, "no soy una carpeta");

        // Act
        Exception? error = await Record.ExceptionAsync(() => _store.SaveAsync(Calibration(rows: 1)));

        // Assert
        Assert.IsAssignableFrom<IOException>(error);
        Assert.Equal(damaged, await File.ReadAllTextAsync(_store.FilePath));
        Assert.False(File.Exists(_store.FilePath + ".tmp"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Load_Version1WithAnExplicitVersionOfOneOrLess_IsMigratedAsFormat1(int version)
    {
        // Arrange (QA3-010: antes se trataba como «de una versión más nueva»)
        JsonObject json = JsonNode.Parse(await File.ReadAllTextAsync(FixturePath(InProgressFixture)))!.AsObject();
        json["Version"] = version;
        await File.WriteAllTextAsync(_store.FilePath, json.ToJsonString());

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.NotNull(loaded);
        Assert.Equal(5, Assert.Single(loaded!.Points).Rows.Count);
        Assert.Equal(CalibrationDocument.CurrentVersion, loaded.Version);
    }

    // ---------------------------------------------------------------- Copia del formato 1 (QA3-001)

    [Fact]
    public async Task Save_Version1Draft_WhenAnIdenticalCopyAlreadyExists_DoesNotDuplicateIt()
    {
        // Arrange: la copia del formato 1 ya tiene exactamente este borrador.
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        File.Copy(FixturePath(InProgressFixture), _store.LegacyBackupPath);
        CalibrationDocument migrated = (await _store.LoadAsync())!;

        // Act
        await _store.SaveAsync(migrated);

        // Assert
        Assert.Empty(Directory.GetFiles(_directory, SeriesDraftFileStore.LegacyDatedBackupPrefix + "*"));
    }

    [Fact]
    public async Task Save_Version1Draft_WhenAnotherCopyExists_MakesADatedCopyAndKeepsTheOldOne()
    {
        // Arrange
        const string stale = "{ \"copia\": \"antigua\" }";
        await File.WriteAllTextAsync(_store.LegacyBackupPath, stale);
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        byte[] current = await File.ReadAllBytesAsync(_store.FilePath);
        CalibrationDocument migrated = (await _store.LoadAsync())!;

        // Act
        await _store.SaveAsync(migrated);

        // Assert
        Assert.Equal(stale, await File.ReadAllTextAsync(_store.LegacyBackupPath));
        string dated = Assert.Single(Directory.GetFiles(_directory, SeriesDraftFileStore.LegacyDatedBackupPrefix + "*"));
        Assert.Equal("serie-borrador.v1-20261124-101500.json", Path.GetFileName(dated));
        Assert.Equal(current, await File.ReadAllBytesAsync(dated));
    }

    [Fact]
    public async Task Save_IsDurable_AndLeavesNoTemporary()
    {
        // Act
        await _store.SaveAsync(Calibration(rows: 2));
        await _store.SaveAsync(Calibration(rows: 3));

        // Assert
        Assert.Equal(3, (await _store.LoadAsync())!.Points[0].Rows.Count);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    private static CalibrationDocument Calibration(int rows, double density = 998.2) => new(
        SeriesTestData.Settings(CalibrationMethod.MassVolume, rows),
        [FlowPointDocument.FromSeriesRows(Enumerable.Range(1, rows).Select(n => SeriesTestData.CompletedRow(n)).ToList(), true, density)]);

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Series", "Fixtures", name);
}
