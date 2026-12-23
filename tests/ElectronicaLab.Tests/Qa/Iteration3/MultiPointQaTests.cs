using System.Diagnostics;
using System.Text.Json.Nodes;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Infrastructure.Storage;
using ElectronicaLab.Tests.Series;
using ElectronicaLab.Tests.Wizard;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit.Abstractions;

namespace ElectronicaLab.Tests.Qa.Iteration3;

/// <summary>
/// QA iteración 3: varios puntos de caudal. Migración del borrador del formato 1 (prioridad: el usuario tiene uno real en
/// curso), exactitud por punto frente a <see cref="CalibrationCalculator"/> directo, flujo del operario y rendimiento.
/// Todo en carpetas temporales; nunca toca la carpeta de datos real.
/// </summary>
public sealed class MultiPointQaTests : IDisposable
{
    private const string InProgressFixture = "serie-borrador-v1-en-curso.json";
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-qa3", Guid.NewGuid().ToString("N"));
    private readonly SeriesDraftFileStore _store;
    private readonly BibliotecaInstrumentos _library = BibliotecaInstrumentos.PorDefecto();
    private readonly ITestOutputHelper _output;

    public MultiPointQaTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_directory);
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

    // ---------------------------------------------------------------- Migración

    [Fact]
    public async Task Load_Version1ClosedWhileMeasuring_RunningRowBecomesPending_AndCompletedRowsAreIdentical()
    {
        // Arrange: borrador real en curso con la fila 3 «midiendo» (la app se cerró durante la compuerta).
        JsonObject json = await ReadFixtureAsync(InProgressFixture);
        json["Rows"]![2]!["Status"] = "Running";
        await File.WriteAllTextAsync(_store.FilePath, json.ToJsonString());
        CalibrationDocument? reference = CalibrationDocument.FromSeries(
            System.Text.Json.JsonSerializer.Deserialize<SeriesDocument>(await File.ReadAllTextAsync(FixturePath(InProgressFixture)), JsonOptions())!);

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.NotNull(loaded);
        FlowPointDocument point = Assert.Single(loaded!.Points);
        Assert.Equal(5, point.Rows.Count);
        Assert.Equal(SeriesRowStatus.Pending, point.Rows[2].Fca().Status);
        Assert.Equal(reference.Points[0].Rows[0], point.Rows[0]);
        Assert.Equal(reference.Points[0].Rows[1], point.Rows[1]);
        Assert.Equal(998.23, point.ReferenceDensity);
    }

    [Fact]
    public async Task Load_Version1_DoesNotModifyTheFileOnDisk()
    {
        // Arrange
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        byte[] before = await File.ReadAllBytesAsync(_store.FilePath);

        // Act: abrir la app (solo lectura) no debe tocar el borrador ni crear la copia todavía.
        _ = await _store.LoadAsync();
        _ = await _store.LoadAsync();

        // Assert
        Assert.Equal(before, await File.ReadAllBytesAsync(_store.FilePath));
        Assert.False(File.Exists(_store.LegacyBackupPath));
    }

    [Fact]
    public async Task SaveAfterMigration_ThenLoad_KeepsEveryRowAndTheDensity()
    {
        // Arrange
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        CalibrationDocument migrated = (await _store.LoadAsync())!;

        // Act
        await _store.SaveAsync(migrated);
        CalibrationDocument reloaded = (await _store.LoadAsync())!;

        // Assert
        Assert.Equal(migrated.Settings, reloaded.Settings);
        Assert.Equal(migrated.Points[0].Rows, reloaded.Points[0].Rows);
        Assert.Equal(migrated.Points[0].ReferenceDensity, reloaded.Points[0].ReferenceDensity);
        Assert.Equal(CalibrationDocument.CurrentVersion, JsonNode.Parse(await File.ReadAllTextAsync(_store.FilePath))!["Version"]!.GetValue<int>());
        Assert.False(File.Exists(_store.FilePath + ".tmp"));
    }

    [Fact]
    public async Task PageContinuesMigratedDraft_TheSavedVersion2KeepsTheOldRowsAndAddsTheNewOnes()
    {
        // Arrange: la página recupera el borrador real migrado y el operario pulsa «Iniciar» para seguir midiendo.
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        CalibrationDocument migrated = (await _store.LoadAsync())!;
        var acquirer = new ScriptedRowAcquirer();
        for (int i = 0; i < 3; i++)
        {
            acquirer.EnqueueResult(new RowAcquisition(301_100 + i, 30_200 + i, TimeSpan.FromSeconds(120), 2510, 251.7));
        }

        using var context = new WizardTestContext(acquirer);
        context.DraftStore.LoadAsync(default).ReturnsForAnyArgs(migrated);
        CalibrationDocument? lastSaved = null;
        context.DraftStore.WhenForAnyArgs(store => store.SaveAsync(default!, default)).Do(call => lastSaved = call.Arg<CalibrationDocument>());
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);
        await _store.SaveAsync(lastSaved!);
        CalibrationDocument reloaded = (await _store.LoadAsync())!;

        // Assert: filas 1 y 2 intactas (pulsos, T, P), filas 3–5 medidas ahora, densidad y KF del borrador.
        FlowPointDocument point = Assert.Single(reloaded.Points);
        Assert.Equal(migrated.Points[0].Rows[0], point.Rows[0]);
        Assert.Equal(migrated.Points[0].Rows[1], point.Rows[1]);
        Assert.All(point.Rows, row => Assert.Equal(SeriesRowStatus.Completed, row.Fca().Status));
        Assert.True(point.IsFinished);
        Assert.Equal(998.23, point.ReferenceDensity);
        Assert.Equal(migrated.Settings, reloaded.Settings);
        Assert.True(File.Exists(_store.LegacyBackupPath));
    }

    [Fact]
    public async Task Save_WhenAStaleVersion1BackupExists_StillKeepsACopyOfTheCurrentVersion1Draft()
    {
        // Arrange: copia antigua de otra calibración (p. ej. se probó la versión nueva, se volvió a la anterior y se midió
        // otra serie, que la versión anterior guarda en formato 1 encima del borrador).
        await File.WriteAllTextAsync(_store.LegacyBackupPath, "{ \"copia\": \"antigua\" }");
        File.Copy(FixturePath(InProgressFixture), _store.FilePath);
        byte[] current = await File.ReadAllBytesAsync(_store.FilePath);
        CalibrationDocument migrated = (await _store.LoadAsync())!;

        // Act
        await _store.SaveAsync(migrated);

        // Assert: el formato 1 que estaba en disco debería conservarse en alguna copia.
        bool preserved = Directory.EnumerateFiles(_directory, "serie-borrador*.json")
            .Any(path => File.ReadAllBytes(path).AsSpan().SequenceEqual(current));
        Assert.True(preserved, "El borrador v1 actual no se conservó en ninguna copia.");
    }

    [Fact]
    public async Task Save_OverAnUnreadableDraft_KeepsACopyOfIt()
    {
        // Arrange: borrador v1 truncado (p. ej. corte de luz con la escritura en caché del disco).
        string text = await File.ReadAllTextAsync(FixturePath(InProgressFixture));
        string truncated = text[..(text.Length / 2)];
        await File.WriteAllTextAsync(_store.FilePath, truncated);
        Assert.Null(await _store.LoadAsync());

        // Act: el operario empieza una calibración nueva y se autoguarda.
        await _store.SaveAsync(new CalibrationDocument(SeriesTestData.Settings(), [FlowPointDocument.FromSeriesRows([SeriesTestData.CompletedRow(1)], false)]));

        // Assert: la copia de cuarentena va a la subcarpeta «respaldos» (decisión de la corrección; la prueba original solo
        // buscaba en la carpeta de datos).
        bool preserved = Directory.EnumerateFiles(_directory, "*", SearchOption.AllDirectories).Any(path => File.ReadAllText(path) == truncated);
        Assert.True(preserved, "El borrador ilegible se perdió sin copia.");
    }

    [Theory]
    [InlineData("""{ "Settings": null, "Rows": [] }""")]
    [InlineData("""[1, 2, 3]""")]
    [InlineData("""{ "Version": "dos", "Settings": { "Method": "VolumeVolume", "ReferenceKFactor": 1, "UnderTestKFactor": 1, "GateSeconds": 1, "RowCount": 1 } }""")]
    [InlineData("""{ "Version": 2, "Settings": { "Method": "VolumeVolume", "ReferenceKFactor": 1, "UnderTestKFactor": 1, "GateSeconds": 1, "RowCount": 1 }, "Points": [ { "Rows": [], "IsFinished": false } ] }""")]
    [InlineData("""{ "Version": 2, "Settings": { "Method": "Otro", "ReferenceKFactor": 1, "UnderTestKFactor": 1, "GateSeconds": 1, "RowCount": 1 }, "Points": [] }""")]
    [InlineData("")]
    public async Task Load_DamagedDraft_ReturnsNullWithoutThrowing(string content)
    {
        // Arrange
        await File.WriteAllTextAsync(_store.FilePath, content);

        // Act
        CalibrationDocument? loaded = await _store.LoadAsync();

        // Assert
        Assert.Null(loaded);
    }

    [Fact]
    public async Task Load_Version2PointWithThirtyOneRows_IsRejected()
    {
        // Arrange
        var rows = Enumerable.Range(1, SeriesSettingsValidator.MaxRowCount + 1).Select(n => SeriesTestData.CompletedRow(n)).ToList();
        await _store.SaveAsync(new CalibrationDocument(SeriesTestData.Settings(rows: rows.Count), [FlowPointDocument.FromSeriesRows(rows, true)]));

        // Act / Assert
        Assert.Null(await _store.LoadAsync());
    }

    // ---------------------------------------------------------------- Exactitud

    [Fact]
    public void CalculateAll_MassVolume_EachPointEqualsTheEngineAloneWithItsOwnDensityAndAmbient()
    {
        // Arrange: tres caudales con densidad y ambiente distintos en cada punto.
        CalibrationDocument calibration = ThreeMassVolumePoints();
        CalibrationInputs common = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.MassVolume, new DateTime(2026, 11, 24));
        var calculator = new CalibrationCalculator();

        // Act
        IReadOnlyList<PointCalculation> points = calculator.CalculateAll(calibration, common, _library);

        // Assert: cada punto = una serie sola con sus datos (igualdad exacta, no aproximada).
        Assert.All(points, point => Assert.True(point.IsValid, point.ErrorMessage));
        for (int index = 0; index < points.Count; index++)
        {
            FlowPointDocument source = calibration.Points[index];
            CalibrationInputs alone = common with { AmbientInitial = source.AmbientInitial, AmbientFinal = source.AmbientFinal };
            CalibrationOutcome expected = new CalibrationCalculator().Calculate(calibration.PointSeries(index), alone, BibliotecaInstrumentos.PorDefecto());
            CalibrationOutcome actual = points[index].Outcome!;
            Assert.Equal(expected.MeterFactor, actual.MeterFactor);
            Assert.Equal(expected.MeterFactorUncertainty, actual.MeterFactorUncertainty);
            Assert.Equal(expected.ErrorPercent, actual.ErrorPercent);
            Assert.Equal(expected.CorrectedKFactor, actual.CorrectedKFactor);
            Assert.Equal(expected.ReportedUncertaintyPercent, actual.ReportedUncertaintyPercent);
            Assert.Equal(expected.Point.Caudal, actual.Point.Caudal);
            Assert.Equal(source.ReferenceDensity, actual.StandardDensityUsed);
            Assert.Equal(source.AmbientInitial, points[index].Inputs.AmbientInitial);
        }
    }

    [Fact]
    public void CalculateAll_PointOrderDoesNotChangeEachPointResult()
    {
        // Arrange: mismos puntos en orden inverso (el motor no debe arrastrar estado de un punto al siguiente).
        CalibrationDocument calibration = ThreeMassVolumePoints();
        CalibrationDocument reversed = calibration with { Points = calibration.Points.Reverse().ToList() };
        CalibrationInputs common = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.MassVolume, new DateTime(2026, 11, 24));
        var calculator = new CalibrationCalculator();

        // Act
        IReadOnlyList<PointCalculation> forward = calculator.CalculateAll(calibration, common, _library);
        IReadOnlyList<PointCalculation> backward = calculator.CalculateAll(reversed, common, _library);

        // Assert
        for (int index = 0; index < forward.Count; index++)
        {
            CalibrationOutcome a = forward[index].Outcome!;
            CalibrationOutcome b = backward[forward.Count - 1 - index].Outcome!;
            Assert.Equal(a.MeterFactor, b.MeterFactor);
            Assert.Equal(a.ReportedUncertaintyPercent, b.ReportedUncertaintyPercent);
        }
    }

    [Fact]
    public void CalculateAll_TenPointsOfThirtyRows_IsFastEnoughToRecalculateOnEveryKeystroke()
    {
        // Arrange
        SeriesSettings settings = SeriesTestData.Settings(CalibrationMethod.MassVolume, rows: 30);
        var points = Enumerable.Range(0, CalibrationDocument.MaxPoints)
            .Select(p => FlowPointDocument.FromSeriesRows(
                Enumerable.Range(1, 30).Select(n => SeriesTestData.CompletedRow(n, (30_000 * (p + 1)) + n, (30_090 * (p + 1)) + (n * 3))).ToList(),
                true,
                997.0 + (p * 0.1),
                new AmbientReading(20 + p * 0.1, 50, 660),
                new AmbientReading(20.5 + p * 0.1, 51, 661)))
            .ToList();
        var calibration = new CalibrationDocument(settings, points);
        CalibrationInputs common = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.MassVolume, new DateTime(2026, 11, 24));
        var calculator = new CalibrationCalculator();
        _ = calculator.CalculateAll(calibration, common, _library); // calentamiento (JIT)

        // Act
        var watch = Stopwatch.StartNew();
        const int runs = 5;
        IReadOnlyList<PointCalculation> result = [];
        for (int i = 0; i < runs; i++)
        {
            result = calculator.CalculateAll(calibration, common, _library);
        }

        watch.Stop();
        double perRunMs = watch.Elapsed.TotalMilliseconds / runs;
        _output.WriteLine($"CalculateAll 10×30: {perRunMs:0.0} ms por recálculo");

        // Assert: el recálculo se hace en el hilo de la UI con cada tecla en las páginas 2 y 3.
        Assert.All(result, point => Assert.True(point.IsValid, point.ErrorMessage));
        Assert.True(perRunMs < 250, $"Recalcular 10×30 tarda {perRunMs:0} ms (> 250 ms bloquea la escritura).");
    }

    [Fact]
    public async Task SaveDraft_TenPointsOfThirtyRows_StaysSmallAndFast()
    {
        // Arrange
        var points = Enumerable.Range(0, CalibrationDocument.MaxPoints)
            .Select(_ => FlowPointDocument.FromSeriesRows(Enumerable.Range(1, 30).Select(n => SeriesTestData.CompletedRow(n)).ToList(), true, 998.2))
            .ToList();
        var calibration = new CalibrationDocument(SeriesTestData.Settings(CalibrationMethod.MassVolume, 30), points);
        await _store.SaveAsync(calibration);

        // Act
        var watch = Stopwatch.StartNew();
        await _store.SaveAsync(calibration);
        CalibrationDocument? loaded = await _store.LoadAsync();
        watch.Stop();
        long size = new FileInfo(_store.FilePath).Length;
        _output.WriteLine($"Borrador 10×30: {size / 1024} KiB, guardar+leer {watch.ElapsedMilliseconds} ms");

        // Assert
        Assert.Equal(10, loaded!.Points.Count);
        Assert.True(watch.ElapsedMilliseconds < 1000);
    }

    // ---------------------------------------------------------------- Flujo del operario

    [Fact]
    public async Task Reset_Point_ClearsItsDensityAndAmbient_AsTheConfirmationSays()
    {
        // Arrange: punto medido con densidad y ambiente escritos.
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 2, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await context.Page.SetPointAmbientAsync(0, new AmbientReading(19, 48, 655), new AmbientReading(20, 49, 656));

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert: tras «Restablecer» el punto vuelve a medirse desde cero; no debe arrastrar datos de la medición borrada.
        Assert.Equal(string.Empty, context.Page.ReferenceDensityText);
        Assert.Null(context.Page.Points[0].AmbientInitial);
        Assert.Null(context.Page.Points[0].AmbientFinal);
    }

    [Fact]
    public async Task ResetAll_WithMeasuredPoints_IsAudited_LikeRemovePoint()
    {
        // Arrange: dos puntos medidos.
        var acquirer = new ScriptedRowAcquirer();
        for (int i = 0; i < 4; i++)
        {
            acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        }

        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.PointAudit.ClearReceivedCalls();

        // Act
        await context.Page.ResetAllCommand.ExecuteAsync(null);

        // Assert: se borraron 4 filas medidas de 2 puntos; debería quedar constancia (quién, cuándo, cuántas filas).
        Assert.NotEmpty(context.PointAudit.ReceivedCalls());
    }

    [Fact]
    public async Task StopMidPoint_ThenCloseAndReopen_ContinuesTheSamePointFromThePendingRow()
    {
        // Arrange: dos puntos; en el punto 2 se mide una fila y se pulsa «Parar» durante la segunda.
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.EnqueueResult(new RowAcquisition(60_000, 60_200, TimeSpan.FromSeconds(120), 500, 501.6));
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        CalibrationDocument? lastSaved = null;
        using (var context = new WizardTestContext(acquirer))
        {
            context.DraftStore.WhenForAnyArgs(store => store.SaveAsync(default!, default)).Do(call => lastSaved = call.Arg<CalibrationDocument>());
            context.FillValidSettings(rows: 2);
            await context.Page.StartCommand.ExecuteAsync(null);
            await context.Page.AddPointCommand.ExecuteAsync(null);
            Task running = context.Page.StartCommand.ExecuteAsync(null);
            await acquirer.WaitUntilCalledAsync(4);
            context.Page.StopCommand.Execute(null);
            await running;
        }

        // Act: guardar en el almacén real y reabrir con una página nueva.
        await _store.SaveAsync(lastSaved!);
        CalibrationDocument reopened = (await _store.LoadAsync())!;
        using var after = new WizardTestContext(new ScriptedRowAcquirer());
        after.DraftStore.LoadAsync(default).ReturnsForAnyArgs(reopened);
        await after.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(2, after.Page.Points.Count);
        Assert.Same(after.Page.Points[1], after.Page.SelectedPoint);
        Assert.True(after.Page.Points[0].IsFinished);
        Assert.False(after.Page.Points[1].IsFinished);
        Assert.Equal(1, after.Page.Points[1].CompletedCount);
        Assert.Equal(SeriesRowStatus.Pending, after.Page.Points[1].Rows[1].Status);
        Assert.True(after.Page.StartCommand.CanExecute(null));
        Assert.False(after.Page.AddPointCommand.CanExecute(null));
        Assert.False(after.Page.CanEditSettings);
    }

    [Fact]
    public async Task ValidateForNext_SeveralPoints_PrefixesPointAndRow()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        for (int i = 0; i < 4; i++)
        {
            acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        }

        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Page.Rows[1].UnderTestPressureText = string.Empty;
        foreach (SeriesRowViewModel row in context.Page.Rows.Take(1))
        {
            row.ReferenceTemperatureText = "20";
            row.UnderTestTemperatureText = "20";
            row.ReferencePressureText = "250";
            row.UnderTestPressureText = "240";
        }

        // Act
        IReadOnlyList<string> problems = context.Page.ValidateForNext();

        // Assert
        Assert.NotEmpty(problems);
        Assert.All(problems, problem => Assert.StartsWith("Punto 2 · Fila 2", problem, StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- Exportación

    [Fact]
    public async Task ExportResults_TenPoints_SheetNamesAreUniqueAndValidForExcel()
    {
        // Arrange
        CalibrationDocument calibration = ThreeMassVolumePoints();
        var ten = new CalibrationDocument(calibration.Settings, Enumerable.Range(0, 10).Select(i => calibration.Points[i % 3]).ToList());
        CalibrationInputs common = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.MassVolume, new DateTime(2026, 11, 24));
        IReadOnlyList<PointCalculation> points = new CalibrationCalculator().CalculateAll(ten, common, _library);
        string path = Path.Combine(_directory, "resultados.xlsx");
        var header = new ExportHeader(DateTimeOffset.UnixEpoch, "=HYPERLINK(\"http://x\")", "FCA3100", IsSimulated: true);

        // Act
        await new CalibrationFileExporter().ExportResultsAsync(new CalibrationResultsExport(ten, header, [], common, [new CounterCalculation(CounterKind.Fca3100, points)], null), path);

        // Assert
        using var workbook = new ClosedXML.Excel.XLWorkbook(path);
        List<string> names = workbook.Worksheets.Select(sheet => sheet.Name).ToList();
        Assert.Equal(1 + (10 * 3) + 1, names.Count);   // + «Gráficas» al final
        Assert.Equal(names.Count, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(names, name => Assert.True(name.Length <= 31));
        Assert.Contains("Incertidumbre P10", names);
        Assert.DoesNotContain(workbook.Worksheets.SelectMany(sheet => sheet.CellsUsed()), cell => cell.HasFormula);
    }

    // ---------------------------------------------------------------- Ayudas

    private static CalibrationDocument ThreeMassVolumePoints()
    {
        SeriesSettings settings = SeriesTestData.Settings(CalibrationMethod.MassVolume, rows: 3);
        FlowPointDocument Point(int factor, double density, double ambientT, double ambientP) => FlowPointDocument.FromSeriesRows(
            Enumerable.Range(1, 3).Select(n => SeriesTestData.CompletedRow(n, (30_000 * factor) + (n * 5), (30_090 * factor) + (n * 9))).ToList(),
            true,
            density,
            new AmbientReading(ambientT, 45, ambientP),
            new AmbientReading(ambientT + 1, 47, ambientP + 1));
        return new CalibrationDocument(settings, [Point(1, 998.2, 18, 650), Point(2, 997.1, 22, 660), Point(4, 996.0, 26, 670)]);
    }

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Series", "Fixtures", name);

    private static async Task<JsonObject> ReadFixtureAsync(string name) =>
        JsonNode.Parse(await File.ReadAllTextAsync(FixturePath(name)))!.AsObject();

    private static System.Text.Json.JsonSerializerOptions JsonOptions() =>
        new() { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
}
