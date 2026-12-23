using System.Globalization;
using System.Text.Json.Nodes;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Application.Signatures;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Instruments;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.Series;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Qa.Iteration2;

/// <summary>
/// QA iteración 2: archivo no válido que se pierde (QA2-001), fallo de la auditoría después de escribir (QA2-002),
/// <c>instrumentos.json</c> manipulado (QA2-003, QA2-004), auditoría por campo (QA2-005, QA2-006) y copias de respaldo
/// (QA2-007). Todo en una carpeta temporal.
/// </summary>
/// <remarks>
/// Ajustes respecto a la versión de QA (corrección de la iteración 2):
/// <list type="bullet">
/// <item>QA2-002: el doble hacía fallar <c>IAuditLog.WriteAsync</c> con <c>InvalidOperationException</c>, pero la
/// implementación real (<c>HmacAuditLog.WriteAsync</c>) nunca lanza: registra el fallo y sigue, así que en producción el
/// hueco era silencioso. El guardado usa ahora <c>WriteRequiredAsync</c> (todo o nada, lanza
/// <c>AuditWriteException</c>); la prueba hace fallar ese método y comprueba además que el archivo se deshace, que el
/// usuario ve un mensaje claro y que el reintento audita.</item>
/// <item>QA2-001: la copia del archivo no válido va a la subcarpeta <c>respaldos</c>, así que la búsqueda recorre también
/// las subcarpetas.</item>
/// <item>QA2-007: ya no existe un <c>.bak</c> único que sustituir; las pruebas bloquean el antiguo <c>.bak</c> y dejan
/// copias de solo lectura en <c>respaldos</c>.</item>
/// <item>Lista de 200 000 puntos: ahora supera los límites de carga (4 MB, 500 puntos por instrumento) y se trata como
/// archivo no válido; se comprueba que se rechaza rápido y que una lista en el límite sigue cargando y comparando rápido.</item>
/// </list>
/// </remarks>
public sealed class InstrumentLibraryRobustnessQaTests : IDisposable
{
    private static readonly DateTimeOffset _now = new(2026, 11, 12, 15, 0, 0, TimeSpan.Zero);

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLab-qa2", "tests", Guid.NewGuid().ToString("N"));
    private readonly InstrumentLibraryFileStore _store;
    private readonly ISessionService _session = Substitute.For<ISessionService>();
    private readonly IAuditLog _audit = Substitute.For<IAuditLog>();
    private readonly IDialogService _dialogs = Substitute.For<IDialogService>();
    private readonly IWindowService _windows = Substitute.For<IWindowService>();
    private readonly ManualTimeProvider _clock = new(_now);
    private readonly ElectronicSignatureLedger _ledger;
    private readonly UserSession _user = new(Guid.NewGuid(), "qa", "qa@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch);
    private readonly InstrumentLibraryService _service;
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public InstrumentLibraryRobustnessQaTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-BO");
        _store = new InstrumentLibraryFileStore(
            new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })),
            NullLogger<InstrumentLibraryFileStore>.Instance,
            _clock);
        _ledger = new ElectronicSignatureLedger(_clock);
        _session.Current.Returns(_user);
        _dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(true);
        _windows.ShowSignatureDialog(default!, default!, default!).ReturnsForAnyArgs(call => TestSignatures.For(_user, _clock, ledger: _ledger, meaning: call.ArgAt<string>(0) ?? TestSignatures.SaveMeaning));
        _service = new InstrumentLibraryService(_store, _session, _audit, _ledger, _clock, NullLogger<InstrumentLibraryService>.Instance);
    }

    private string FilePath => Path.Combine(_directory, InstrumentLibraryFileStore.FileName);

    private ElectronicSignature Signature => TestSignatures.For(_user, _clock, ledger: _ledger);

    public void Dispose()
    {
        _service.Dispose();
        _store.Dispose();
        CultureInfo.CurrentCulture = _previousCulture;
        if (Directory.Exists(_directory))
        {
            foreach (string file in Directory.GetFiles(_directory, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(_directory, recursive: true);
        }
    }

    // ---------- Auditoría ----------

    [Fact]
    public void Compare_PointInsertedBetweenExistingFlows_AuditsOnlyTheNewPoint()
    {
        // Arrange: certificado con 5 puntos; se añade uno entre el 1.º y el 2.º (los puntos se guardan ordenados por caudal).
        BibliotecaInstrumentos before = BibliotecaInstrumentos.PorDefecto();
        before.Patrones[0].PuntosCertificado = [new(100, 0.999), new(400, 0.998), new(800, 0.997), new(1200, 0.996), new(1600, 0.995)];
        BibliotecaInstrumentos after = before.Clonar();
        after.Patrones[0].PuntosCertificado.Insert(1, new PuntoCertificadoPatron(250, 0.9985));

        // Act
        IReadOnlyList<InstrumentLibraryChange> changes = InstrumentLibraryChanges.Compare(before, after);

        // Assert: un punto nuevo es UN cambio, no «cambiaron los puntos 2..5 y se añadió el 6».
        InstrumentLibraryChange change = Assert.Single(changes);
        Assert.Equal("Punto Q=250", change.Field);
        Assert.Null(change.Before);
    }

    [Fact]
    public void Compare_PointWithSameFlowAndOtherFactor_IsOneModification()
    {
        BibliotecaInstrumentos before = BibliotecaInstrumentos.PorDefecto();
        before.Patrones[0].PuntosCertificado = [new(100, 0.999), new(400, 0.998)];
        BibliotecaInstrumentos after = before.Clonar();
        after.Patrones[0].PuntosCertificado[1].FactorMedidor = 0.9975;

        InstrumentLibraryChange change = Assert.Single(InstrumentLibraryChanges.Compare(before, after));

        Assert.Equal("Punto Q=400", change.Field);
        Assert.Equal("MF=0.998; U=-", change.Before);
        Assert.Equal("MF=0.9975; U=-", change.After);
    }

    [Fact]
    public async Task Save_FileWithSamePointsInOtherOrder_IsNotReportedAsChange()
    {
        // Arrange: archivo escrito por FlujoCal o a mano con los puntos sin ordenar.
        BibliotecaInstrumentos unsorted = BibliotecaInstrumentos.PorDefecto();
        unsorted.Patrones[0].PuntosCertificado = [new(1600, 0.995), new(100, 0.999), new(800, 0.997), new(400, 0.998)];
        await File.WriteAllTextAsync(PrepareFilePath(), unsorted.ATexto());

        // Act: el usuario guarda sin cambiar nada (mismos datos).
        InstrumentLibrarySaveResult result = await _service.SaveAsync(unsorted.Clonar(), Signature);

        // Assert
        Assert.Equal(InstrumentLibrarySaveStatus.NoChanges, result.Status);
    }

    [Fact]
    public void Describe_FittedCoefficientsWithLongCode_FitsInTheAuditDetail()
    {
        // Arrange: código de 40 caracteres (máximo permitido) y coeficientes con todas sus cifras, como los deja el ajuste.
        var change = new InstrumentLibraryChange(
            InstrumentKind.Standard,
            new string('X', 40),
            "Coeficientes",
            "[0.9949296817534797; -3.2346512345678904E-06; 2.4121412345678904E-09; -6.2072212345678904E-13]",
            "[0.9949301234567891; -3.2351234567890123E-06; 2.4129876543210987E-09; -6.2081234567890123E-13]");

        // Act
        string detail = InstrumentLibraryChanges.Describe(change);

        // Assert: el detalle de auditoría se trunca a 256 caracteres (AuditEntryConfiguration.DetailMaxLength).
        Assert.True(detail.Length <= 256, $"El detalle tiene {detail.Length} caracteres: se perdería el valor nuevo al truncar.");
    }

    [Fact]
    public async Task Save_AuditFailsAfterWritingTheFile_UserGetsAMessageAndTheAppDoesNotCrash()
    {
        // Arrange: archivo guardado; la auditoría falla («database is locked») al guardar el cambio siguiente.
        await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "qa");
        string before = await File.ReadAllTextAsync(FilePath);
        _audit.WriteRequiredAsync(default!, default).ReturnsForAnyArgs(
            Task.FromException(new AuditWriteException("No se pudo escribir en el registro de auditoría.", new InvalidOperationException("SQLite Error 5: 'database is locked'."))));
        using var viewModel = new InstrumentLibraryViewModel(_service, _dialogs, _windows, _clock, NullLogger<InstrumentLibraryViewModel>.Instance);
        await viewModel.LoadCommand.ExecuteAsync(null);
        StandardEditorViewModel editor = Assert.IsType<StandardEditorViewModel>(viewModel.Editor);
        editor.Description += " (QA)";

        // Act
        Exception? error = await Record.ExceptionAsync(() => viewModel.SaveCommand.ExecuteAsync(null));

        // Assert: sin excepción, mensaje claro, el archivo vuelve a como estaba y los cambios siguen en pantalla.
        Assert.Null(error);
        _dialogs.Received(1).ShowMessage("No se pudo guardar", InstrumentLibraryAuditException.RevertedMessage, DialogKind.Error);
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
        Assert.True(viewModel.HasUnsavedChanges);

        // Act 2: la auditoría vuelve a funcionar y el usuario reintenta.
        _audit.WriteRequiredAsync(default!, default).ReturnsForAnyArgs(Task.CompletedTask);
        await viewModel.SaveCommand.ExecuteAsync(null);

        // Assert 2: el reintento NO responde «sin cambios»: guarda y audita (2 llamadas: la fallida y la del reintento).
        await _audit.Received(2).WriteRequiredAsync(
            Arg.Is<IReadOnlyList<AuditEvent>>(events => events.Any(entry => entry.Detail!.Contains("(QA)", StringComparison.Ordinal))),
            Arg.Any<CancellationToken>());
        Assert.Contains("(QA)", await File.ReadAllTextAsync(FilePath), StringComparison.Ordinal);
    }

    // ---------- instrumentos.json manipulado ----------

    [Theory]
    [InlineData("VigenciaAnios", "100000")]
    [InlineData("VigenciaAnios", "-5")]
    [InlineData("Codigo", "null")]
    [InlineData("Coeficientes", "null")]
    [InlineData("Coeficientes", "[0.99]")]
    [InlineData("PuntosCertificado", "null")]
    [InlineData("FechaCalibracion", "\"9999-12-31T00:00:00\"")]
    [InlineData("PuntosCertificado", "[null, { \"Caudal\": 100, \"FactorMedidor\": 0.999 }]")]
    public async Task ManipulatedStandardField_ConfigurationScreenLoadsWithoutCrashing(string field, string json)
    {
        // Arrange
        await WriteManipulatedAsync(root => root["Patrones"]![0]![field] = JsonNode.Parse(json));
        using var viewModel = new InstrumentLibraryViewModel(_service, _dialogs, _windows, _clock, NullLogger<InstrumentLibraryViewModel>.Instance);

        // Act
        Exception? error = await Record.ExceptionAsync(() => viewModel.LoadCommand.ExecuteAsync(null));

        // Assert
        Assert.Null(error);
        Assert.NotEmpty(viewModel.Instruments);
    }

    [Fact]
    public async Task ManipulatedValidity_IsTreatedAsExpiredAndTheUserIsWarned()
    {
        // Arrange
        await WriteManipulatedAsync(root => root["Patrones"]![0]!["VigenciaAnios"] = 100000);
        using var viewModel = new InstrumentLibraryViewModel(_service, _dialogs, _windows, _clock, NullLogger<InstrumentLibraryViewModel>.Instance);

        // Act
        await viewModel.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(CertificateValidityStatus.Expired, viewModel.Instruments[0].ValidityStatus);
        Assert.True(viewModel.HasLibraryWarning);
        _dialogs.Received(1).ShowMessage("Se corrigieron datos de la biblioteca", Arg.Is<string>(text => text.Contains("vigencia", StringComparison.Ordinal)), DialogKind.Warning);
    }

    [Fact]
    public async Task NullStandardEntry_ConfigurationScreenLoadsWithoutCrashing()
    {
        // Arrange
        await WriteManipulatedAsync(root => root["Patrones"]!.AsArray().Insert(0, null));
        using var viewModel = new InstrumentLibraryViewModel(_service, _dialogs, _windows, _clock, NullLogger<InstrumentLibraryViewModel>.Instance);

        // Act
        Exception? error = await Record.ExceptionAsync(() => viewModel.LoadCommand.ExecuteAsync(null));

        // Assert: la entrada vacía se ignora y los 5 patrones reales se muestran.
        Assert.Null(error);
        Assert.Equal(5, viewModel.Instruments.Count(item => item.Kind == InstrumentKind.Standard));
    }

    [Theory]
    [InlineData("VigenciaAnios", "100000")]
    [InlineData("Coeficientes", "null")]
    [InlineData("Coeficientes", "[0.99]")]
    [InlineData("IncertidumbreMF", "-1")]
    public async Task ManipulatedStandardField_WizardStepTwoDoesNotCrashAndDoesNotCalculateSilently(string field, string json)
    {
        // Arrange: todos los patrones con el campo manipulado (así da igual cuál elija el paso 2 por defecto).
        await WriteManipulatedAsync(root =>
        {
            foreach (JsonNode? standard in root["Patrones"]!.AsArray())
            {
                standard![field] = JsonNode.Parse(json);
            }
        });
        var workspace = new CalibrationWorkspace(new CalibrationCalculator(), _service, _clock);

        // Act
        Exception? error = await Record.ExceptionAsync(() => workspace.PrepareAsync(SeriesTestData.Completed()));

        // Assert: o se calcula con un aviso, o se explica el problema; nunca una excepción sin controlar.
        Assert.Null(error);
        Assert.True(workspace.HasOutcome is false || workspace.Outcome!.Warnings.Count > 0, "Se calculó con un patrón no válido sin ningún aviso.");
        Assert.True(workspace.HasOutcome || workspace.ErrorMessage is not null, "No se calculó y no se explica por qué.");
    }

    [Theory]
    [InlineData("1e400")]
    [InlineData("\"NaN\"")]
    [InlineData("\"Infinity\"")]
    public async Task NonFiniteCoefficient_LoadsTheDefaultLibraryAndNeverANonFiniteNumber(string literal)
    {
        // Arrange
        await File.WriteAllTextAsync(PrepareFilePath(), WithFirstCoefficient(literal));

        // Act
        InstrumentLibraryLoadResult result = await _store.LoadAsync();

        // Assert
        Assert.True(result.UsedDefaultsBecauseInvalid);
        Assert.All(result.Library.Patrones.SelectMany(standard => standard.Coeficientes), value => Assert.True(double.IsFinite(value)));
    }

    [Fact]
    public async Task NonFiniteCoefficient_WizardStepTwoWarnsThatItUsesTheFactoryLibrary()
    {
        // Arrange
        await File.WriteAllTextAsync(PrepareFilePath(), WithFirstCoefficient("1e400"));
        var workspace = new CalibrationWorkspace(new CalibrationCalculator(), _service, _clock);

        // Act
        await workspace.PrepareAsync(SeriesTestData.Completed());

        // Assert: el resultado lleva, el primero, el aviso de que se calcula con la biblioteca de fábrica.
        Assert.NotNull(workspace.LibraryWarning);
        Assert.Equal(workspace.LibraryWarning, workspace.Outcome!.Warnings[0]);
        Assert.True(double.IsFinite(workspace.Outcome.MeterFactor));
    }

    [Fact]
    public async Task CorruptFile_IsNotLostAfterTwoSavesFromTheScreen()
    {
        // Arrange: biblioteca del usuario con un error de sintaxis (p. ej. editada a mano).
        string original = BibliotecaInstrumentos.PorDefecto().ATexto().Replace("\"Descripcion\": \"", "\"Descripcion\": \"Mi certificado 2026 ", StringComparison.Ordinal) + ",";
        await File.WriteAllTextAsync(PrepareFilePath(), original);

        // Act: la pantalla muestra la biblioteca de fábrica (ahora con aviso); el usuario guarda dos cambios.
        bool warned = false;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            InstrumentLibraryLoadResult loaded = await _service.LoadAsync();
            warned |= loaded.UsedDefaultsBecauseInvalid && loaded.WarningText is not null;
            BibliotecaInstrumentos library = loaded.Library;
            library.Patrones[0].Descripcion = "Edición " + attempt.ToString(CultureInfo.InvariantCulture);
            await _service.SaveAsync(library, Signature);
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        // Assert: el contenido original sigue existiendo en algún archivo de la carpeta de datos (o de sus subcarpetas).
        bool survives = Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Any(path => File.ReadAllText(path) == original);
        Assert.True(survives, "El instrumentos.json original (no válido) se perdió: ni el archivo ni las copias lo conservan.");
        Assert.True(warned, "No se avisó de que el archivo no era válido.");
    }

    [Fact]
    public async Task HugeCertificatePointList_IsRejectedQuicklyAsAnInvalidFile()
    {
        // Arrange: 200 000 puntos (≈ 14 MB) en un patrón: mucho más que cualquier certificado.
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[0].PuntosCertificado = [.. Enumerable.Range(1, 200_000).Select(index => new PuntoCertificadoPatron(index, 0.995))];
        await File.WriteAllTextAsync(PrepareFilePath(), library.ATexto());
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        InstrumentLibraryLoadResult loaded = await _store.LoadAsync();

        // Assert
        watch.Stop();
        Assert.True(loaded.UsedDefaultsBecauseInvalid);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {watch.Elapsed.TotalSeconds:F1} s.");
    }

    [Fact]
    public async Task CertificatePointListAtTheLimit_LoadsAndComparesInReasonableTime()
    {
        // Arrange
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        library.Patrones[0].PuntosCertificado = [.. Enumerable.Range(1, InstrumentLibraryLoadCheck.MaxPointsPerInstrument).Select(index => new PuntoCertificadoPatron(index, 0.995))];
        await File.WriteAllTextAsync(PrepareFilePath(), library.ATexto());
        var watch = System.Diagnostics.Stopwatch.StartNew();

        // Act
        InstrumentLibraryLoadResult loaded = await _store.LoadAsync();
        IReadOnlyList<InstrumentLibraryChange> changes = InstrumentLibraryChanges.Compare(loaded.Library, InstrumentLibraryService.Normalize(loaded.Library));

        // Assert
        watch.Stop();
        Assert.Equal(InstrumentLibraryLoadCheck.MaxPointsPerInstrument, loaded.Library.Patrones[0].PuntosCertificado.Count);
        Assert.Empty(changes);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Tardó {watch.Elapsed.TotalSeconds:F1} s.");
    }

    // ---------- Copias de respaldo ----------

    [Fact]
    public async Task Save_WhenLegacyBakPathIsBlockedByADirectory_StillSavesAndLeavesNoTemporary()
    {
        // Arrange: primer guardado normal; después alguien deja una carpeta con el nombre del antiguo .bak.
        await _store.SaveAsync(BibliotecaInstrumentos.PorDefecto(), "qa");
        Directory.CreateDirectory(_store.LegacyBackupPath);
        BibliotecaInstrumentos edited = BibliotecaInstrumentos.PorDefecto();
        edited.Patrones[0].Descripcion = "Cambio QA";

        // Act
        Exception? error = await Record.ExceptionAsync(() => _store.SaveAsync(edited, "qa"));

        // Assert
        Assert.Null(error);
        Assert.Contains("Cambio QA", await File.ReadAllTextAsync(FilePath), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Save_WhenBackupsAreReadOnly_StillSavesAndRotates()
    {
        // Arrange: copias de solo lectura (p. ej. copiadas desde un USB o un CD) y un .bak antiguo de solo lectura.
        for (int index = 0; index < IInstrumentLibraryStore.MaxBackups + 1; index++)
        {
            BibliotecaInstrumentos version = BibliotecaInstrumentos.PorDefecto();
            version.Patrones[0].Descripcion = "Versión " + index.ToString(CultureInfo.InvariantCulture);
            await _store.SaveAsync(version, "qa");
            _clock.Advance(TimeSpan.FromSeconds(1));
        }

        await File.WriteAllTextAsync(_store.LegacyBackupPath, "antiguo");
        foreach (string file in Directory.GetFiles(_store.BackupDirectory).Append(_store.LegacyBackupPath))
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        BibliotecaInstrumentos third = BibliotecaInstrumentos.PorDefecto();
        third.Patrones[0].Descripcion = "Tercero";

        // Act
        Exception? error = await Record.ExceptionAsync(() => _store.SaveAsync(third, "qa"));

        // Assert
        Assert.Null(error);
        Assert.Contains("Tercero", await File.ReadAllTextAsync(FilePath), StringComparison.Ordinal);
        Assert.Equal(IInstrumentLibraryStore.MaxBackups, (await _store.ListBackupsAsync()).Count);
    }

    private string PrepareFilePath()
    {
        Directory.CreateDirectory(_directory);
        return FilePath;
    }

    private static string WithFirstCoefficient(string literal)
    {
        string text = BibliotecaInstrumentos.PorDefecto().ATexto();
        int start = text.IndexOf("\"Coeficientes\": [", StringComparison.Ordinal) + "\"Coeficientes\": [".Length;
        int end = text.IndexOf(',', start);
        return text[..start] + literal + text[end..];
    }

    private async Task WriteManipulatedAsync(Action<JsonNode> change)
    {
        JsonNode root = JsonNode.Parse(BibliotecaInstrumentos.PorDefecto().ATexto())!;
        change(root);
        await File.WriteAllTextAsync(PrepareFilePath(), root.ToJsonString());
    }
}
