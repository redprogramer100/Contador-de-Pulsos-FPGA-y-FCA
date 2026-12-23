using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Tests.Series;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>
/// Varios puntos de caudal en una calibración: el usuario ajusta la línea, pulsa «Iniciar» (N filas de T s), pulsa
/// «Siguiente caudal» y vuelve a «Iniciar»; cada punto se calcula como una serie y se resume en las páginas 2 y 3.
/// </summary>
public sealed class MultiPointCalibrationTests
{
    /// <summary>Fila con el caudal indicado: pulsos del IBP = Q[L/min]·KF·T/60 con KF = 100 y T = 120 s.</summary>
    private static RowAcquisition RowAt(double flowLitersPerMinute, double ratio = 0.997) =>
        new((long)Math.Round(flowLitersPerMinute * 200 * ratio), (long)Math.Round(flowLitersPerMinute * 200), TimeSpan.FromSeconds(120), 250, 250.75);

    private static async Task MeasureThreePointsAsync(WizardTestContext context, ScriptedRowAcquirer acquirer, int rows = 2)
    {
        foreach (double flow in new[] { 150.0, 300.0, 600.0 })
        {
            for (int row = 0; row < rows; row++)
            {
                acquirer.EnqueueResult(RowAt(flow + row));
            }
        }

        context.FillValidSettings(rows);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);
    }

    private static void FillAllManualData(WizardTestContext context)
    {
        foreach (FlowPointViewModel point in context.Page.Points)
        {
            context.Page.SelectedPoint = point;
            context.FillManualData();
        }
    }

    [Fact]
    public async Task ThreePoints_WithTheSimulatedCounter_EachPointHasItsOwnRows_AndFlowsToResultsAndUncertainty()
    {
        // Arrange: FCA3100 simulado (250 Hz / 252 Hz) y reloj falso que avanza con cada espera.
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        using var client = new Fca3100Client(
            new SimulatedFca3100TransportFactory(clock),
            Options.Create(new Fca3100Options { TimeoutMilliseconds = 1000, ConnectAttempts = 1, TestGateMilliseconds = 50 }),
            clock,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<Fca3100Client>.Instance);
        await client.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        await client.ArmAsync(Fca3100Settings.Default);
        using var context = new WizardTestContext(new MultiCounterRowAcquirer([new Fca3100PulseCounter(client, client, clock)], clock), client);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.FillValidSettings(rows: 2);
        context.Page.GateSecondsText = "2";

        // Act: tres caudales, cada uno con «Iniciar»; entre ellos, «Siguiente caudal».
        await context.Page.StartCommand.ExecuteAsync(null);
        Assert.False(context.Page.StartCommand.CanExecute(null));
        await context.Page.AddPointCommand.ExecuteAsync(null);
        Assert.Equal(0, context.Page.CompletedCount);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert (página 1)
        Assert.Equal([1, 2, 3], context.Page.Points.Select(point => point.Number));
        Assert.All(context.Page.Points, point =>
        {
            Assert.True(point.IsFinished);
            Assert.Equal(2, point.CompletedCount);
            Assert.All(point.Rows, row => Assert.Equal(500, row.ReferencePulses));
            Assert.StartsWith($"Punto {point.Number} · Q = ", point.Label, StringComparison.Ordinal);
        });
        Assert.Equal(6, context.Page.Points.SelectMany(point => point.Rows).Distinct().Count());
        Assert.Same(context.Page.Points[2], context.Page.SelectedPoint);
        await context.PointAudit.Received(1).PointAddedAsync(2, 2, Arg.Any<CancellationToken>());
        await context.PointAudit.Received(1).PointAddedAsync(3, 3, Arg.Any<CancellationToken>());
        await context.Calibration.ReceivedWithAnyArgs(1).ApplyAsync(default!, default);
        await context.DraftStore.Received().SaveAsync(
            Arg.Is<CalibrationDocument>(doc => doc.Points.Count == 3 && doc.Points.All(point => point.IsFinished && point.CompletedRows.Count() == 2)),
            Arg.Any<CancellationToken>());

        // Act + Assert (páginas 2 y 3)
        FillAllManualData(context);
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(2, wizard.CurrentStep);
        Assert.True(wizard.Workspace.AllPointsValid);
        Assert.Equal(3, wizard.Results.PointSummaries.Count);
        Assert.All(wizard.Results.PointSummaries, summary => Assert.True(summary.IsValid));
        wizard.Results.SelectedPointIndex = 1;
        Assert.Same(wizard.Workspace.Points[1].Outcome, wizard.Results.Outcome);
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(3, wizard.CurrentStep);
        Assert.Equal(1, wizard.Uncertainty.SelectedPointIndex);
        Assert.NotEmpty(wizard.Uncertainty.Budget);
    }

    [Fact]
    public async Task AddPoint_IsOnlyAvailableWhenEveryPointIsFinished()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(RowAt(150));
        acquirer.Enqueue(ScriptedRowAcquirer.CommunicationFailure);
        using var context = new WizardTestContext(acquirer);
        Assert.False(context.Page.AddPointCommand.CanExecute(null));
        context.FillValidSettings(rows: 2);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert: el punto 1 quedó a medias (fila 2 inválida): primero hay que terminarlo.
        Assert.False(context.Page.AddPointCommand.CanExecute(null));
        await context.Page.FinishCommand.ExecuteAsync(null);
        Assert.True(context.Page.AddPointCommand.CanExecute(null));
    }

    [Fact]
    public async Task AddPoint_CreatesAnEmptyPointWithTheSameN_AndKeepsTheSharedSettingsLocked()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 3);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Act
        await context.Page.AddPointCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(2, context.Page.Points.Count);
        FlowPointViewModel second = context.Page.Points[1];
        Assert.Same(second, context.Page.SelectedPoint);
        Assert.Equal(3, second.Rows.Count);
        Assert.All(second.Rows, row => Assert.Equal(SeriesRowStatus.Pending, row.Status));
        Assert.Same(second.Rows, context.Page.Rows);
        Assert.False(context.Page.IsFinished);
        Assert.True(context.Page.StartCommand.CanExecute(null));
        Assert.False(context.Page.CanEditSettings);
        Assert.True(context.Page.HasMultiplePoints);
        Assert.Equal("Punto 2 de 2", context.Page.PointsSummary.Replace('\u00A0', ' '));
        Assert.Contains("Iniciar", context.Page.StatusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AddPoint_StopsAtTenPoints_LikeTheSpreadsheet()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Act
        for (int point = 2; point <= CalibrationDocument.MaxPoints; point++)
        {
            await context.Page.AddPointCommand.ExecuteAsync(null);
            await context.Page.StartCommand.ExecuteAsync(null);
        }

        // Assert
        Assert.Equal(10, context.Page.Points.Count);
        Assert.False(context.Page.AddPointCommand.CanExecute(null));
    }

    [Fact]
    public async Task SelectingAnEarlierPoint_ShowsItsTable_AndItsManualDataCanBeCompleted()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);
        context.DraftStore.ClearReceivedCalls();

        // Act
        context.Page.SelectedPoint = context.Page.Points[0];
        context.Page.Rows[1].ReferenceTemperatureText = "19,5";

        // Assert
        Assert.Same(context.Page.Points[0].Rows, context.Page.Rows);
        Assert.Equal(0, context.Page.SelectedPointIndex);
        Assert.Contains("Punto 1", context.Page.StatusText, StringComparison.Ordinal);
        Assert.Equal(150.5, context.Page.Points[0].MeanUnderTestFlow!.Value, 6);
        Assert.Equal(600.5, context.Page.Points[2].MeanUnderTestFlow!.Value, 6);
        await context.DraftStore.Received(1).SaveAsync(Arg.Is<CalibrationDocument>(doc => doc.Points[0].Rows[1].ReferenceTemperatureCelsius == 19.5), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task SelectingAnotherPoint_WhileMeasuring_IsIgnored()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(RowAt(150));
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(2);

        // Act
        context.Page.SelectedPoint = context.Page.Points[0];

        // Assert
        Assert.Same(context.Page.Points[1], context.Page.SelectedPoint);
        Assert.False(context.Page.CanChangePoint);
        Assert.False(context.Page.AddPointCommand.CanExecute(null));
        Assert.False(context.Page.RemovePointCommand.CanExecute(null));
        context.Page.StopCommand.Execute(null);
        await measuring;
        Assert.True(context.Page.CanChangePoint);
    }

    [Fact]
    public async Task ValidateForNext_SaysWhichPointAndRowIsMissingData()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);
        FillAllManualData(context);
        context.Page.Points[1].Rows[0].UnderTestPressureText = string.Empty;

        // Act
        IReadOnlyList<string> problems = context.Page.ValidateForNext();

        // Assert
        string problem = Assert.Single(problems);
        Assert.StartsWith("Punto 2 · Fila 1:", problem, StringComparison.Ordinal);
        Assert.Contains("Presión IBP", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValidateForNext_EmptyTrailingPoint_AsksToMeasureOrRemoveIt()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await context.Page.AddPointCommand.ExecuteAsync(null);

        // Act
        string problem = Assert.Single(context.Page.ValidateForNext());

        // Assert
        Assert.Contains("Punto 2", problem, StringComparison.Ordinal);
        Assert.Contains("Eliminar punto", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MassVolume_DensityIsPerPoint_AndAMissingOneNamesThePoint()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();

        // Act
        context.Page.ReferenceDensityText = "abc";

        // Assert
        Assert.Equal("998,2", context.Page.Points[0].ReferenceDensityText.Replace('.', ','));
        Assert.NotNull(context.Page.ReferenceDensityError);
        Assert.Null(context.Page.Points[0].ReferenceDensityError);
        string problem = Assert.Single(context.Page.ValidateForNext());
        Assert.StartsWith("Punto 2 · ", problem, StringComparison.Ordinal);
        Assert.Contains("densidad del patrón", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reset_WithSeveralPoints_OnlyClearsTheSelectedPoint_AndKeepsTheDraft()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);
        context.Page.SelectedPoint = context.Page.Points[1];

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).Confirm("Restablecer el punto", Arg.Is<string>(text => text.Contains("punto 2", StringComparison.Ordinal)), "Restablecer", "Cancelar", true);
        Assert.Equal(3, context.Page.Points.Count);
        Assert.All(context.Page.Points[1].Rows, row => Assert.Equal(SeriesRowStatus.Pending, row.Status));
        Assert.False(context.Page.Points[1].IsFinished);
        Assert.Equal(2, context.Page.Points[0].CompletedCount);
        Assert.Equal(2, context.Page.Points[2].CompletedCount);
        Assert.False(context.Page.CanEditSettings);
        Assert.True(context.Page.StartCommand.CanExecute(null));
        await context.DraftStore.DidNotReceiveWithAnyArgs().DeleteAsync(default);
    }

    [Fact]
    public async Task RemovePoint_AfterConfirmation_RenumbersAudits_AndKeepsTheOthers()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);
        FlowPointViewModel third = context.Page.Points[2];
        context.Page.SelectedPoint = context.Page.Points[1];

        // Act
        await context.Page.RemovePointCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).Confirm("Eliminar el punto", Arg.Any<string>(), "Eliminar", "Cancelar", true);
        Assert.Equal(2, context.Page.Points.Count);
        Assert.Equal([1, 2], context.Page.Points.Select(point => point.Number));
        Assert.Same(third, context.Page.Points[1]);
        Assert.Same(context.Page.Points[0], context.Page.SelectedPoint);
        await context.PointAudit.Received(1).PointRemovedAsync(2, 2, 2, Arg.Any<CancellationToken>());
        await context.DraftStore.Received().SaveAsync(Arg.Is<CalibrationDocument>(doc => doc.Points.Count == 2), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task RemovePoint_UserCancels_KeepsEverything()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);
        context.Dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        // Act
        await context.Page.RemovePointCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(3, context.Page.Points.Count);
        await context.PointAudit.DidNotReceiveWithAnyArgs().PointRemovedAsync(default, default, default, default);
    }

    [Fact]
    public async Task RemovingTheOnlyMeasuredPoint_UnlocksTheSharedSettings()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        context.Page.SelectedPoint = context.Page.Points[0];
        Assert.False(context.Page.CanEditSettings);

        // Act
        await context.Page.RemovePointCommand.ExecuteAsync(null);

        // Assert
        FlowPointViewModel remaining = Assert.Single(context.Page.Points);
        Assert.Equal(1, remaining.Number);
        Assert.True(context.Page.CanEditSettings);
        await context.DraftStore.Received(1).DeleteAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ResetAll_LeavesASingleEmptyPoint_AndDeletesTheDraft()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);

        // Act
        await context.Page.ResetAllCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).Confirm("Restablecer toda la calibración", Arg.Any<string>(), "Restablecer todo", "Cancelar", true);
        FlowPointViewModel point = Assert.Single(context.Page.Points);
        Assert.Same(point, context.Page.SelectedPoint);
        Assert.Equal(2, point.Rows.Count);
        Assert.False(point.HasMeasuredRows);
        Assert.True(context.Page.CanEditSettings);
        await context.DraftStore.Received(1).DeleteAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Load_Version2DraftWithThreePoints_RestoresAllAndSelectsTheLastOne()
    {
        // Arrange
        using var context = new WizardTestContext();
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 2);
        var draft = new CalibrationDocument(
            series.Settings,
            [
                FlowPointDocument.FromSeriesRows(series.Rows, true, 998.1, new AmbientReading(18, 50, 654)),
                FlowPointDocument.FromSeriesRows(series.Rows, true, 998.3),
                FlowPointDocument.FromSeriesRows([series.Rows[0], SeriesTestData.PendingRow(2)], false, 998.4),
            ]);
        context.DraftStore.LoadAsync(default).ReturnsForAnyArgs(draft);

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(3, context.Page.Points.Count);
        Assert.Same(context.Page.Points[2], context.Page.SelectedPoint);
        Assert.Equal("998,4", context.Page.ReferenceDensityText.Replace('.', ','));
        Assert.Equal(new AmbientReading(18, 50, 654), context.Page.Points[0].AmbientInitial);
        Assert.True(context.Page.StartCommand.CanExecute(null));
        Assert.Contains("3 puntos", context.Page.InfoText, StringComparison.Ordinal);
        // Lo medido vuelve idéntico (las T/P de los datos de prueba, como 20,1 + 0,1, se muestran con 6 decimales).
        Assert.Equal(
            draft.Points.SelectMany(point => point.Rows).Select(row => row.ToSeriesRow(CounterKind.Fca3100)).Select(row => (row.Status, row.ReferencePulses, row.UnderTestPulses, row.Computed)),
            context.Page.CurrentDocument!.Points.SelectMany(point => point.Rows).Select(row => row.ToSeriesRow(CounterKind.Fca3100)).Select(row => (row.Status, row.ReferencePulses, row.UnderTestPulses, row.Computed)));
    }

    [Fact]
    public async Task Export_FromStepOne_SendsEveryPoint()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        await MeasureThreePointsAsync(context, acquirer);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\serie.xlsx");

        // Act
        await context.Page.ExportCommand.ExecuteAsync(null);

        // Assert
        await context.Exporter.Received(1).ExportSeriesAsync(
            Arg.Is<CalibrationDocument>(doc => doc.Points.Count == 3 && doc.Points.All(point => point.CompletedRows.Count() == 2)),
            Arg.Any<ExportHeader>(),
            Arg.Any<IReadOnlyList<CounterExportInfo>>(),
            @"C:\temp\serie.xlsx",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Results_ShowOneSummaryRowPerPoint_WithItsOwnFlowAndMf()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        await MeasureThreePointsAsync(context, acquirer);
        FillAllManualData(context);

        // Act
        await wizard.NextCommand.ExecuteAsync(null);

        // Assert
        IReadOnlyList<PointSummaryRow> summaries = wizard.Results.PointSummaries;
        Assert.Equal([1, 2, 3], summaries.Select(summary => summary.Number));
        Assert.Equal(150.5, summaries[0].Flow!.Value, 6);
        Assert.Equal(300.5, summaries[1].Flow!.Value, 6);
        Assert.Equal(600.5, summaries[2].Flow!.Value, 6);
        Assert.All(summaries, summary => Assert.Equal((1 - summary.MeterFactor!.Value) * 100, summary.ErrorPercent!.Value, 9));
        Assert.True(wizard.Results.HasMultiplePoints);
        Assert.Equal(0, wizard.Results.SelectedPointIndex);
        Assert.StartsWith("Punto 1 · Q = ", wizard.Results.SelectedPointTitle, StringComparison.Ordinal);

        // Elegir el punto 3 cambia el detalle (filas) de la página 2.
        wizard.Results.SelectedPointIndex = 2;
        Assert.Equal(2, wizard.Results.RowResults.Count);
        Assert.Equal(summaries[2].MeterFactor, wizard.Results.Outcome!.MeterFactor);
    }

    [Fact]
    public async Task Uncertainty_ChangingPointWithAHalfWrittenAmbient_KeepsWhatWasTypedAndWarns()
    {
        // Arrange (QA3-008): en el punto 2 se escriben T y HR del ambiente inicial, pero todavía no la presión.
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        await MeasureThreePointsAsync(context, acquirer);
        FillAllManualData(context);
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        UncertaintyPageViewModel page = wizard.Uncertainty;
        page.SelectedPointIndex = 1;
        page.InitialTemperatureText = "19";
        page.InitialHumidityText = "48";
        Assert.NotNull(page.InputErrorText);

        // Act: se elige el punto 1 en la tabla resumen.
        page.SelectedPointIndex = 0;

        // Assert: los campos muestran el punto 1 y un aviso dice que el ambiente del punto 2 está a medias (no se usa).
        Assert.Equal(string.Empty, page.InitialTemperatureText);
        Assert.Contains("punto 2", page.IncompleteAmbientText, StringComparison.Ordinal);
        Assert.Null(wizard.Workspace.Calibration!.Points[1].AmbientInitial);

        // Al volver al punto 2 reaparece lo escrito con su error, y al completarlo se guarda y desaparece el aviso.
        page.SelectedPointIndex = 1;
        Assert.Equal("19", page.InitialTemperatureText);
        Assert.Equal("48", page.InitialHumidityText);
        Assert.NotNull(page.InputErrorText);
        Assert.Null(page.IncompleteAmbientText);
        page.InitialPressureText = "655";
        Assert.Null(page.InputErrorText);
        Assert.Equal(655, context.Page.Points[1].AmbientInitial!.PressureHectopascal);
        page.SelectedPointIndex = 0;
        Assert.Null(page.IncompleteAmbientText);
    }

    [Fact]
    public async Task Uncertainty_AmbientIsPerPoint_AndIsSavedInTheDraft()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        await MeasureThreePointsAsync(context, acquirer);
        FillAllManualData(context);
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        UncertaintyPageViewModel page = wizard.Uncertainty;
        page.SelectedPointIndex = 1;
        context.DraftStore.ClearReceivedCalls();

        // Act
        page.InitialTemperatureText = "19";
        page.InitialHumidityText = "48";
        page.InitialPressureText = "655";

        // Assert: solo el punto 2 tiene ese ambiente, y su presión atmosférica cambia su cálculo.
        Assert.Null(page.InputErrorText);
        Assert.Equal(655, wizard.Workspace.Calibration!.Points[1].AmbientInitial!.PressureHectopascal);
        Assert.Null(wizard.Workspace.Calibration.Points[0].AmbientInitial);
        Assert.Equal(655, wizard.Workspace.Points[1].Inputs.AmbientInitial!.PressureHectopascal);
        Assert.Equal(655, context.Page.Points[1].AmbientInitial!.PressureHectopascal);
        await context.DraftStore.Received().SaveAsync(
            Arg.Is<CalibrationDocument>(doc => doc.Points[1].AmbientInitial != null && doc.Points[0].AmbientInitial == null),
            Arg.Any<CancellationToken>());

        // Al volver al punto 1 los campos muestran su ambiente (vacío) y no se borra el del punto 2.
        page.SelectedPointIndex = 0;
        Assert.Equal(string.Empty, page.InitialPressureText);
        Assert.Equal(655, wizard.Workspace.Calibration.Points[1].AmbientInitial!.PressureHectopascal);
        page.SelectedPointIndex = 1;
        Assert.Equal("655", page.InitialPressureText);
    }

    [Fact]
    public async Task Uncertainty_Export_SendsEveryPointResult()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        await MeasureThreePointsAsync(context, acquirer);
        FillAllManualData(context);
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\resultado.xlsx");

        // Act
        await wizard.Uncertainty.ExportCommand.ExecuteAsync(null);

        // Assert
        await context.Exporter.Received(1).ExportResultsAsync(
            Arg.Is<CalibrationResultsExport>(results => results.Calibration.Points.Count == 3
                && results.Calculations.Single().Points.Count == 3 && results.Calculations.Single().Points.All(point => point.IsValid)),
            @"C:\temp\resultado.xlsx",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Next_FromStepTwo_WithAnInvalidPoint_NamesIt()
    {
        // Arrange: el polinomio del patrón no da un MFp válido a 600 L/min (solo afecta al punto 3).
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        await MeasureThreePointsAsync(context, acquirer);
        FillAllManualData(context);
        await wizard.NextCommand.ExecuteAsync(null);
        string code = wizard.Workspace.Inputs!.StandardCode;
        double[] coefficients = wizard.Workspace.Library!.BuscarPatron(code)!.Coeficientes;
        coefficients[0] = 1;
        coefficients[1] = -1.0 / 450;
        coefficients[2] = 0;
        coefficients[3] = 0;
        wizard.Workspace.Recalculate();

        // Act
        await wizard.NextCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(2, wizard.CurrentStep);
        Assert.False(wizard.Workspace.AllPointsValid);
        Assert.True(wizard.Workspace.Points[0].IsValid);
        Assert.False(wizard.Workspace.Points[2].IsValid);
        context.Dialogs.Received(1).ShowMessage("No hay resultado", Arg.Is<string>(text => text.Contains("Punto 3", StringComparison.Ordinal)), DialogKind.Warning);
    }
}
