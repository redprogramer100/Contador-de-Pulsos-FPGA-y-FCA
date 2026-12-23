using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Infrastructure.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Tests.Series;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>
/// Asistente con dos contadores (ADR 0012): selector, lecturas por contador, fallo de uno solo y repetición solo del que
/// falta, bloqueo por cambio del factor ppm, resultados por contador, comparación y validación. El flujo completo «Ambos»
/// (2 puntos × 3 filas) se prueba con los dos simuladores reales; el resto con el adquisidor guionizado.
/// </summary>
public sealed class TwoCountersWizardTests
{
    // ---------- Flujo completo con los simuladores ----------

    [Fact]
    public async Task Both_TwoPointsThreeRows_WithSimulators_FlowsToResultsWithComparisonAndValidation()
    {
        // Arrange: los dos simuladores cuentan la misma señal (250 Hz / 252 Hz) con el reloj real (compuertas de 0,5 s).
        TimeProvider clock = TimeProvider.System;
        var signal = new SimulatedFlowSignal();
        using var fcaClient = new Fca3100Client(
            new SimulatedFca3100TransportFactory(clock, signal),
            Options.Create(new Fca3100Options { TimeoutMilliseconds = 2000, ConnectAttempts = 1, TestGateMilliseconds = 50 }),
            clock,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<Fca3100Client>.Instance);
        using var fpgaClient = new FpgaCounterClient(
            new SimulatedFpgaTransportFactory(clock, signal) { FrequencyErrorPpm = 0 },
            Options.Create(new FpgaOptions { TimeoutMilliseconds = 2000, ConnectAttempts = 1 }),
            clock,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<FpgaCounterClient>.Instance);
        await fcaClient.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        await fcaClient.ArmAsync(Fca3100Settings.Default);
        await fpgaClient.ConnectAsync(SimulatedFpgaTransportFactory.SimulatedPortName, FpgaCounterSettings.Default);
        var acquirer = new MultiCounterRowAcquirer(
            [new Fca3100PulseCounter(fcaClient, fcaClient, clock), new FpgaPulseCounter(fpgaClient, clock, TimeSpan.FromSeconds(2))],
            clock);
        using var context = new WizardTestContext(acquirer, fcaClient, fpgaClient: fpgaClient);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 3);
        context.Page.GateSecondsText = "0,5";

        // Act: dos caudales.
        await context.Page.StartCommand.ExecuteAsync(null);
        await context.Page.AddPointCommand.ExecuteAsync(null);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert (paso 1): cada fila con las dos lecturas y su diferencia de arranque.
        CalibrationDocument document = context.Page.CurrentDocument!;
        Assert.Equal(CounterSelection.Both, document.Counters);
        Assert.Equal(2, document.Points.Count);
        Assert.All(document.Points.SelectMany(point => point.Rows), row =>
        {
            Assert.True(row.IsCompleted);
            Assert.NotNull(row.StartSkewMilliseconds);
            Assert.Equal(125, row.ReadingFor(CounterKind.Fpga)!.ReferencePulses);     // 250 Hz · 0,5 s exactos
            Assert.True(row.ReadingFor(CounterKind.Fca3100)!.ReferencePulses >= 125);
        });
        Assert.True(context.Page.IsCounterSelectionLocked);
        Assert.NotNull(context.Page.LastStartSkewText);

        // Act + Assert (pasos 2 y 3): resultados por contador, comparación y validación.
        foreach (FlowPointViewModel point in context.Page.Points)
        {
            context.Page.SelectedPoint = point;
            context.FillManualData();
        }

        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(2, wizard.CurrentStep);
        Assert.True(wizard.Results.HasMultipleCounters);
        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], wizard.Workspace.Calculations.Select(calculation => calculation.Counter));
        Assert.Equal(4, wizard.Results.CounterSummaries.Count);
        Assert.All(wizard.Results.CounterSummaries, summary => Assert.True(summary.IsValid, summary.StatusText));
        Assert.True(wizard.Results.HasComparison);
        Assert.Equal(2, wizard.Results.ComparisonRows.Count);
        Assert.All(wizard.Results.ComparisonRows, row => Assert.Equal(3, row.ComparedRows));
        wizard.Results.SelectedCounter = CounterKind.Fpga;
        Assert.Same(wizard.Workspace.Calculations[1].Points[0].Outcome, wizard.Results.Outcome);
        await wizard.NextCommand.ExecuteAsync(null);
        Assert.Equal(3, wizard.CurrentStep);
        Assert.Equal(CounterKind.Fpga, wizard.Uncertainty.SelectedCounter);
        Assert.Equal(5, wizard.Uncertainty.ValidationRows.Count);
        Assert.NotEmpty(wizard.Uncertainty.ValidationVerdictText);
    }

    // ---------- Selector ----------

    [Fact]
    public async Task CounterSelection_IsLockedAfterTheFirstRow_AndChangesTheRowsBefore()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 2);

        // Act: antes de medir se puede cambiar; las filas pasan a tener dos lecturas.
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        Assert.All(context.Page.Rows, row => Assert.Equal(2, row.Readings.Count));
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Page.SelectedCounterSelection = CounterSelection.Fca3100;

        // Assert
        Assert.True(context.Page.IsCounterSelectionLocked);
        Assert.Equal(CounterSelection.Both, context.Page.SelectedCounterSelection);
        Assert.All(acquirer.Requests, request => Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], request));
    }

    [Fact]
    public async Task ResetAll_UnlocksTheCounterSelection()
    {
        using var context = new WizardTestContext(new ScriptedRowAcquirer());
        context.Page.SelectedCounterSelection = CounterSelection.Fpga;
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);

        await context.Page.ResetAllCommand.ExecuteAsync(null);
        context.Page.SelectedCounterSelection = CounterSelection.Both;

        Assert.False(context.Page.IsCounterSelectionLocked);
        Assert.Equal(CounterSelection.Both, context.Page.SelectedCounterSelection);
    }

    [Fact]
    public async Task FpgaOnly_TheTableShowsTheFpgaReading()
    {
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        context.Page.SelectedCounterSelection = CounterSelection.Fpga;
        context.FillValidSettings(rows: 1);

        await context.Page.StartCommand.ExecuteAsync(null);

        Assert.Equal([CounterKind.Fpga], Assert.Single(acquirer.Requests));
        SeriesRowViewModel row = Assert.Single(context.Page.Rows);
        Assert.Equal(ScriptedRowAcquirer.NormalFpgaRow.ReferencePulses, row.ReferencePulses);
        Assert.Null(row.Fca3100Reading);
        Assert.Equal(CounterKind.Fpga, context.Page.CurrentDocument!.SelectedCounters.Single());
    }

    // ---------- Fallo de un contador y repetición ----------

    [Fact]
    public async Task Both_FpgaFails_FcaReadingKept_RetryMeasuresOnlyTheFpga_RowIsNotSimultaneous()
    {
        // Arrange: fila 1 bien; en la fila 2 falla el FPGA; al continuar, la fila 2 solo pide el FPGA.
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueOutcomes();
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Failure(CounterKind.Fpga, "El contador FPGA no respondió."));
        using var context = new WizardTestContext(acquirer);
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 3);

        // Act 1
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert 1: secuencia detenida; la lectura del FCA3100 de la fila 2 se conserva.
        SeriesRowViewModel second = context.Page.Rows[1];
        Assert.True(second.Reading(CounterKind.Fca3100)!.IsCompleted);
        Assert.True(second.Reading(CounterKind.Fpga)!.IsInvalid);
        Assert.Equal([CounterKind.Fpga], second.PendingCounters);
        Assert.Contains("Falta Contador FPGA", second.StatusText, StringComparison.Ordinal);
        context.Dialogs.Received(1).ShowMessage("Falla de comunicación con el Contador FPGA", Arg.Is<string>(text => text.Contains("se conserva", StringComparison.Ordinal)), DialogKind.Error);
        Assert.Equal(2, acquirer.Calls);

        // Act 2
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert 2
        Assert.Equal([CounterKind.Fpga], acquirer.Requests[2]);
        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], acquirer.Requests[3]);
        Assert.True(second.IsCompleted);
        Assert.True(second.IsNonSimultaneous);
        Assert.Null(second.StartSkewMilliseconds);
        Assert.Equal(ScriptedRowAcquirer.ScriptedStartSkewMilliseconds, context.Page.Rows[0].StartSkewMilliseconds);
        Assert.True(context.Page.IsFinished);
        CounterComparisonReport comparison = CounterComparison.Build(context.Page.CurrentDocument!, []);
        Assert.Equal(1, comparison.Points[0].NonSimultaneousRows);
        Assert.Equal([1, 3], comparison.Points[0].Rows.Select(row => row.RowNumber));
    }

    [Fact]
    public async Task Both_FpgaNotReady_StartIsRefused_WithTheReason()
    {
        // Arrange
        using var context = new WizardTestContext(new ScriptedRowAcquirer());
        context.FpgaClient.Mode.Returns(FpgaMode.Manual);
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 1);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage("No se puede iniciar", Arg.Is<string>(text => text.Contains("MANUAL", StringComparison.Ordinal)), DialogKind.Warning);
        Assert.False(context.Page.Rows[0].HasCompletedReading);
    }

    [Fact]
    public async Task Both_OnlyFpgaMissing_FcaDoesNotNeedToBeReady()
    {
        // Arrange: el FCA3100 se desconectó después de medir su lectura; solo falta la del FPGA.
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Failure(CounterKind.Fpga));
        using var context = new WizardTestContext(acquirer);
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Client.State.Returns(InstrumentConnectionState.Disconnected);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal([CounterKind.Fpga], acquirer.Requests[^1]);
        Assert.True(context.Page.Rows[0].IsCompleted);
    }

    [Fact]
    public async Task Both_Finish_KeepsRowsWithOneReading_AndRemovesEmptyOnes()
    {
        // Arrange: fila 1 completa, fila 2 solo FCA3100 (FPGA falló), fila 3 sin medir.
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueOutcomes();
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Failure(CounterKind.Fpga));
        using var context = new WizardTestContext(acquirer);
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 3);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Act
        await context.Page.FinishCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(2, context.Page.Rows.Count);
        Assert.True(context.Page.IsFinished);
        context.FillManualData();
        Assert.Empty(context.Page.ValidateForNext());
        FlowPointDocument point = context.Page.CurrentDocument!.Points[0];
        Assert.Equal(2, point.CompletedRowsFor(CounterKind.Fca3100).Count());
        Assert.Single(point.CompletedRowsFor(CounterKind.Fpga));
    }

    // ---------- Factor ppm ----------

    [Fact]
    public async Task Start_WhenThePpmFactorChangedInThePoint_IsBlockedWithTheExpectedMessage()
    {
        // Arrange: la fila 1 se midió con 16 ppm; ahora el FPGA tiene 12 ppm.
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Success(CounterKind.Fpga, ppm: 16));
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Failure(CounterKind.Fpga));
        using var context = new WizardTestContext(acquirer);
        context.FpgaClient.AppliedSettings.Returns(FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = 16 });
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 3);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FpgaClient.AppliedSettings.Returns(FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = 12 });
        int calls = acquirer.Calls;

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(calls, acquirer.Calls);
        context.Dialogs.Received(1).ShowMessage(
            "No se puede iniciar",
            "El factor de corrección del contador FPGA cambió de 16 a 12 ppm. Vuelve a poner 16 ppm o restablece el punto para medir con el nuevo.",
            DialogKind.Warning);
    }

    [Fact]
    public async Task Start_SamePpmFactor_IsNotBlocked()
    {
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Success(CounterKind.Fpga, ppm: 16));
        acquirer.EnqueueOutcomes(ScriptedRowAcquirer.Failure(CounterKind.Fpga));
        using var context = new WizardTestContext(acquirer);
        context.FpgaClient.AppliedSettings.Returns(FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = 16 });
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);

        await context.Page.StartCommand.ExecuteAsync(null);

        Assert.True(context.Page.IsFinished);
    }

    // ---------- Borrador y exportación ----------

    [Fact]
    public async Task Load_BothDraft_RestoresTheSelectionAndBothReadings()
    {
        // Arrange
        using var context = new WizardTestContext();
        CalibrationDocument draft = SeriesTestData.Both(points: 2, rows: 3);
        context.DraftStore.LoadAsync(default).ReturnsForAnyArgs(draft);

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(CounterSelection.Both, context.Page.SelectedCounterSelection);
        Assert.True(context.Page.IsCounterSelectionLocked);
        Assert.Equal(2, context.Page.Points.Count);
        Assert.All(context.Page.Rows, row => Assert.Equal(2, row.Readings.Count(reading => reading.IsCompleted)));
        // Las lecturas vuelven idénticas (las T/P escritas a mano se muestran redondeadas, como con un contador).
        Assert.Equal(draft.Points[1].Rows.SelectMany(row => row.Readings), context.Page.CurrentDocument!.Points[1].Rows.SelectMany(row => row.Readings));
        Assert.Equal(draft.Points[1].Rows.Select(row => row.StartSkewMilliseconds), context.Page.CurrentDocument!.Points[1].Rows.Select(row => row.StartSkewMilliseconds));
    }

    [Fact]
    public async Task Export_FromStepOne_WithBoth_SendsTheDataOfEachCounter()
    {
        // Arrange
        using var context = new WizardTestContext(new ScriptedRowAcquirer());
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\serie.xlsx");

        // Act
        await context.Page.ExportCommand.ExecuteAsync(null);

        // Assert
        await context.Exporter.Received(1).ExportSeriesAsync(
            Arg.Is<CalibrationDocument>(doc => doc.Counters == CounterSelection.Both),
            Arg.Any<ExportHeader>(),
            Arg.Is<IReadOnlyList<CounterExportInfo>>(counters => counters.Count == 2
                && counters[0].Counter == CounterKind.Fca3100
                && counters[1].Counter == CounterKind.Fpga && counters[1].IsSimulated && counters[1].TimeBaseCorrectionPpm == 0
                && counters[1].InstrumentText!.Contains("SIM-FPGA", StringComparison.Ordinal)),
            @"C:\temp\serie.xlsx",
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Uncertainty_Export_WithBoth_SendsBothCalculationsAndTheComparison()
    {
        // Arrange
        using var context = new WizardTestContext(new ScriptedRowAcquirer());
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\resultado.xlsx");

        // Act
        await wizard.Uncertainty.ExportCommand.ExecuteAsync(null);

        // Assert
        await context.Exporter.Received(1).ExportResultsAsync(
            Arg.Is<CalibrationResultsExport>(results => results.Calculations.Count == 2 && results.Comparison != null && results.Counters.Count == 2),
            @"C:\temp\resultado.xlsx",
            Arg.Any<CancellationToken>());
    }
}
