using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>
/// <c>instrumentos.json</c>: formato de FlujoCal, campos nuevos con valor por defecto, escritura atómica, copias de
/// respaldo con fecha y rotación, cuarentena de archivos no válidos y deshacer un guardado.
/// </summary>
public sealed class InstrumentLibraryFileStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-tests", Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero));
    private readonly InstrumentLibraryFileStore _store;

    public InstrumentLibraryFileStoreTests()
    {
        _store = new InstrumentLibraryFileStore(
            new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })),
            NullLogger<InstrumentLibraryFileStore>.Instance,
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

    [Fact]
    public async Task Load_NoFile_ReturnsTheDefaultLibraryWithoutWarning()
    {
        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        Assert.Equal(InstrumentLibraryOrigin.DefaultsBecauseMissing, result.Origin);
        Assert.False(result.HasWarning);
        Assert.Equal(BibliotecaInstrumentos.PorDefecto().ATexto(), result.Library.ATexto());
    }

    [Fact]
    public async Task SaveThenLoad_RoundTripsTheNewFields()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[2].CaudalEvaluacion = CaudalEvaluacionMF.CaudalIbp;
        library.Patrones[2].PuntosCertificado = [new(500, 0.996, 0.0004), new(1500, 0.9955)];

        // Act
        await _store.SaveAsync(library, "ana");
        InstrumentLibraryLoadResult loaded = await _store.LoadAsync();

        // Assert
        Assert.Equal(InstrumentLibraryOrigin.File, loaded.Origin);
        PatronFlujo standard = loaded.Library.Patrones[2];
        Assert.Equal(CaudalEvaluacionMF.CaudalIbp, standard.CaudalEvaluacion);
        Assert.Equal(2, standard.PuntosCertificado.Count);
        Assert.Equal(0.0004, standard.PuntosCertificado[0].Incertidumbre);
        Assert.Null(standard.PuntosCertificado[1].Incertidumbre);
        Assert.Contains("\"CaudalEvaluacion\": \"CaudalIbp\"", await File.ReadAllTextAsync(_store.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Save_Twice_KeepsThePreviousFileAsADatedBackupWithItsUserAndLeavesNoTemporary()
    {
        // Arrange
        BibliotecaInstrumentos first = BibliotecaInstrumentos.PorDefecto();
        BibliotecaInstrumentos second = first.Clonar();
        second.Patrones[0].Descripcion = "Descripción nueva";

        // Act
        InstrumentLibraryWriteReceipt initial = await _store.SaveAsync(first, "ana");
        _clock.Advance(TimeSpan.FromMinutes(1));
        InstrumentLibraryWriteReceipt replaced = await _store.SaveAsync(second, "luis");

        // Assert
        Assert.False(initial.PreviousExisted);
        Assert.Null(initial.BackupId);
        Assert.Equal("instrumentos-20261112-150100-000.json", replaced.BackupId);
        InstrumentLibraryBackupInfo backup = Assert.Single(await _store.ListBackupsAsync());
        Assert.Equal(replaced.BackupId, backup.Id);
        Assert.Equal("luis", backup.ReplacedBy);
        Assert.Equal(_clock.GetUtcNow(), backup.CreatedAt);
        Assert.Equal(first.ATexto(), await File.ReadAllTextAsync(Path.Combine(_store.BackupDirectory, backup.Id)));
        Assert.Equal(second.ATexto(), await File.ReadAllTextAsync(_store.FilePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        Assert.False(File.Exists(_store.LegacyBackupPath));
    }

    [Fact]
    public async Task Save_ManyTimes_KeepsOnlyTheNewestBackups()
    {
        // Arrange / Act: 14 guardados → 13 copias, se conservan las 10 últimas.
        for (int index = 0; index < 14; index++)
        {
            BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
            library.Patrones[0].Descripcion = $"Versión {index}";
            await _store.SaveAsync(library, "ana");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        // Assert
        IReadOnlyList<InstrumentLibraryBackupInfo> backups = await _store.ListBackupsAsync();
        Assert.Equal(IInstrumentLibraryStore.MaxBackups, backups.Count);
        Assert.True(backups.SequenceEqual(backups.OrderByDescending(backup => backup.CreatedAt)), "Las copias deben ir de la más reciente a la más antigua.");
        InstrumentLibraryParseResult newest = await _store.LoadBackupAsync(backups[0].Id);
        Assert.Equal("Versión 12", newest.Library!.Patrones[0].Descripcion);
        Assert.Equal(IInstrumentLibraryStore.MaxBackups, Directory.GetFiles(_store.BackupDirectory, "*" + InstrumentLibraryFileStore.BackupInfoExtension).Length);
    }

    [Fact]
    public async Task Save_TwoInTheSameMillisecond_GetUniqueBackupNames()
    {
        await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");
        InstrumentLibraryWriteReceipt second = await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");
        InstrumentLibraryWriteReceipt third = await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");

        Assert.NotEqual(second.BackupId, third.BackupId);
        Assert.Equal(2, (await _store.ListBackupsAsync()).Count);
    }

    [Fact]
    public async Task Save_LeftoverTemporaryFromACrash_IsRemoved()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "instrumentos.json.tmp"), "a medias");
        await File.WriteAllTextAsync(Path.Combine(_directory, "instrumentos.json.0123abcd.tmp"), "a medias");

        await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");

        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Save_BackupFolderBlockedByAFile_FailsWithAClearMessageAndKeepsTheFile()
    {
        // Arrange
        await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");
        string original = await File.ReadAllTextAsync(_store.FilePath);
        await File.WriteAllTextAsync(_store.BackupDirectory, "no soy una carpeta");
        BibliotecaInstrumentos edited = BibliotecaInstrumentos.PorDefecto();
        edited.Patrones[0].Descripcion = "Cambio";

        // Act
        InstrumentLibraryStorageException error = await Assert.ThrowsAsync<InstrumentLibraryStorageException>(() => _store.SaveAsync(edited, "ana"));

        // Assert: sin copia no se sobrescribe nada; el mensaje no lleva rutas.
        Assert.Contains("copia de respaldo", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_directory, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, await File.ReadAllTextAsync(_store.FilePath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Revert_RestoresThePreviousContentAndRemovesItsBackup()
    {
        // Arrange
        BibliotecaInstrumentos first = BibliotecaInstrumentos.PorDefecto();
        BibliotecaInstrumentos second = first.Clonar();
        second.Patrones[0].Descripcion = "Se deshará";
        await _store.SaveAsync(first, "ana");
        InstrumentLibraryWriteReceipt receipt = await _store.SaveAsync(second, "ana");

        // Act
        await _store.RevertAsync(receipt);

        // Assert
        Assert.Equal(first.ATexto(), await File.ReadAllTextAsync(_store.FilePath));
        Assert.Empty(await _store.ListBackupsAsync());
    }

    [Fact]
    public async Task Revert_FirstSave_DeletesTheFile()
    {
        InstrumentLibraryWriteReceipt receipt = await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");

        await _store.RevertAsync(receipt);

        Assert.False(File.Exists(_store.FilePath));
    }

    [Theory]
    [InlineData("..\\instrumentos.json")]
    [InlineData("instrumentos.json")]
    [InlineData("instrumentos.invalido-20261112-150000-abcdef12.json")]
    [InlineData("instrumentos-20261112-150000-000.json\\..\\..\\secrets\\audit-hmac-key.bin")]
    public async Task LoadBackup_IdThatIsNotABackupName_IsRejected(string backupId)
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => _store.LoadBackupAsync(backupId));
    }

    [Fact]
    public async Task Load_FlujoCalFileWithoutTheNewFields_UsesTheirDefaults()
    {
        // Arrange: un patrón tal como lo escribe FlujoCal (sin CaudalEvaluacion ni PuntosCertificado).
        Directory.CreateDirectory(_directory);
        const string flujoCalJson = """
            {
              "Version": 1,
              "Patrones": [
                {
                  "Codigo": "FL PR 02",
                  "Descripcion": "Medidor electromagnético",
                  "FechaCalibracion": "2026-01-01T00:00:00",
                  "VigenciaAnios": 1,
                  "Unidad": "L",
                  "EsMasico": false,
                  "Coeficientes": [ 0.9949296817534797, -3.2346458321215113E-06, 2.4121420811479365E-09, -6.207219107767528E-13 ],
                  "IncertidumbreMF": 0.0006955231197403591
                }
              ],
              "Auxiliares": []
            }
            """;
        await File.WriteAllTextAsync(_store.FilePath, flujoCalJson);

        // Act
        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        // Assert: sin el campo, MFp se evalúa con el caudal del patrón (celda B26 de la planilla).
        PatronFlujo standard = Assert.Single(result.Library.Patrones);
        Assert.Equal(InstrumentLibraryOrigin.File, result.Origin);
        Assert.Equal(CaudalEvaluacionMF.CaudalPatron, standard.CaudalEvaluacion);
        Assert.Empty(standard.PuntosCertificado);
        Assert.Equal(-6.207219107767528E-13, standard.Coeficientes[3]);
    }

    [Fact]
    public async Task Load_FileWithUtf8Bom_IsRead()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, BibliotecaInstrumentos.PorDefecto().ATexto(), new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        Assert.Equal(InstrumentLibraryOrigin.File, result.Origin);
    }

    [Theory]
    [InlineData("{ esto no es JSON")]
    [InlineData("{ \"Patrones\": [] }")]
    [InlineData("{ \"Patrones\": [ { \"Codigo\": \"X\", \"CaudalEvaluacion\": \"Desconocido\" } ] }")]
    [InlineData("{ \"Patrones\": [ { \"Codigo\": \"X\", \"CaudalEvaluacion\": 7 } ], \"Auxiliares\": [] }")]
    [InlineData("{ \"Patrones\": null, \"Auxiliares\": [] }")]
    public async Task Load_InvalidFile_FallsBackToTheDefaultLibraryQuarantinesACopyAndLeavesTheOriginal(string content)
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, content);

        // Act
        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        // Assert
        Assert.Equal(InstrumentLibraryOrigin.DefaultsBecauseInvalid, result.Origin);
        Assert.True(result.UsedDefaultsBecauseInvalid);
        Assert.NotEmpty(result.Problems);
        Assert.Equal(BibliotecaInstrumentos.PorDefecto().Patrones.Count, result.Library.Patrones.Count);
        Assert.NotNull(result.QuarantineFileName);
        Assert.Equal(content, await File.ReadAllTextAsync(Path.Combine(_store.BackupDirectory, result.QuarantineFileName!)));
        Assert.Equal(content, await File.ReadAllTextAsync(_store.FilePath));
        Assert.Contains(result.QuarantineFileName!, result.WarningText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Load_SameInvalidFileTwice_QuarantinesItOnlyOnce()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, "{ roto");

        InstrumentLibraryLoadResult first = await _store.LoadAsync();
        _clock.Advance(TimeSpan.FromMinutes(5));
        InstrumentLibraryLoadResult second = await _store.LoadAsync();

        Assert.Equal(first.QuarantineFileName, second.QuarantineFileName);
        Assert.Single(Directory.GetFiles(_store.BackupDirectory, "instrumentos.invalido-*"));
    }

    [Fact]
    public async Task Load_FileLargerThanTheLimit_IsTreatedAsInvalid()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, new string(' ', (int)InstrumentLibraryLoadCheck.MaxFileBytes + 1));

        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        Assert.True(result.UsedDefaultsBecauseInvalid);
        Assert.Contains(result.Problems, problem => problem.Contains("máximo admitido", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Load_DirectoryInsteadOfFile_IsReportedWithoutThrowing()
    {
        Directory.CreateDirectory(_store.FilePath);

        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        Assert.True(result.UsedDefaultsBecauseInvalid);
        Assert.Null(result.QuarantineFileName);
    }

    [Fact]
    public async Task Save_OverAnInvalidFile_KeepsItsQuarantineCopyEvenAfterRotation()
    {
        // Arrange
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(_store.FilePath, "{ roto");

        // Act: 12 guardados seguidos sin haber abierto nunca la pantalla (sin LoadAsync previo).
        for (int index = 0; index < 12; index++)
        {
            await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "ana");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        // Assert: la copia de cuarentena no se rota.
        string quarantine = Assert.Single(Directory.GetFiles(_store.BackupDirectory, "instrumentos.invalido-*"));
        Assert.Equal("{ roto", await File.ReadAllTextAsync(quarantine));
    }
}
