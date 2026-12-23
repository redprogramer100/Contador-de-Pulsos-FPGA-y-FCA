using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Domain.Measurement;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Tests.Series;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>Página 1 del asistente: validaciones de inicio, secuencia, Parar, Terminar, Restablecer, exportación y «Siguiente».</summary>
public sealed class AcquisitionPageViewModelTests
{
    [Fact]
    public async Task Start_NothingConfiguredAndInstrumentDisconnected_SaysWhatIsMissing_AndDoesNotMeasure()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.Client.State.Returns(InstrumentConnectionState.Disconnected);
        context.Page.ReferenceKFactorText = "";
        context.Page.UnderTestKFactorText = "1.000,5";
        context.Page.GateSecondsText = "0";

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage(
            "No se puede iniciar",
            Arg.Is<string>(text => text.Contains("no está conectado", StringComparison.Ordinal)
                && text.Contains("Falta el KF del patrón", StringComparison.Ordinal)
                && text.Contains("KF del IBP no es válido", StringComparison.Ordinal)
                && text.Contains("tiempo de medición T", StringComparison.Ordinal)),
            DialogKind.Warning);
        await context.Acquirer.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
        Assert.False(context.Page.IsMeasuring);
    }

    [Theory]
    [InlineData(InstrumentConnectionState.Connected, "sin armar")]
    [InlineData(InstrumentConnectionState.Error, "en error")]
    public async Task Start_InstrumentNotArmed_Warns(InstrumentConnectionState state, string expected)
    {
        // Arrange
        using var context = new WizardTestContext();
        context.Client.State.Returns(state);
        context.FillValidSettings();

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage("No se puede iniciar", Arg.Is<string>(text => text.Contains(expected, StringComparison.Ordinal)), DialogKind.Warning);
        await context.Acquirer.DidNotReceiveWithAnyArgs().AcquireAsync(default!, default, default, default);
    }

    [Fact]
    public void RowCount_ChangesTheNumberOfEmptyRowsBeforeStarting()
    {
        // Arrange
        using var context = new WizardTestContext();

        // Act
        context.Page.RowCountText = "7";

        // Assert
        Assert.Equal(7, context.Page.Rows.Count);
        Assert.Equal(Enumerable.Range(1, 7), context.Page.Rows.Select(row => row.Number));
    }

    [Fact]
    public async Task Start_ValidSettings_MeasuresEveryRow_WithSpreadsheetFormulas_AndAnnouncesTheEnd()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 3);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.All(context.Page.Rows, row => Assert.Equal(SeriesRowStatus.Completed, row.Status));
        SeriesRowViewModel first = context.Page.Rows[0];
        Assert.Equal(150, first.ReferenceFlow!.Value, 9);               // (30 000 / 100) / 120 s · 60
        Assert.Equal(300.9, first.UnderTestVolume!.Value, 9);           // 30 090 / 100
        Assert.Equal(250, first.ReferenceFrequencyHz);                  // frecuencia que mide el FCA3100
        Assert.Equal(250, first.ToModel().Readings[0].Computed!.ReferenceFrequencyByCountHz, 9); // N/t, interno
        Assert.True(context.Page.IsFinished);
        Assert.False(context.Page.IsMeasuring);
        Assert.False(context.Page.CanEditSettings);
        context.Dialogs.Received(1).ShowMessage("Medición finalizada", Arg.Any<string>());
        await context.DraftStore.Received().SaveAsync(
            Arg.Is<CalibrationDocument>(doc => doc.Points.Count == 1 && doc.Points[0].IsFinished && doc.Points[0].CompletedRows.Count() == 3),
            Arg.Any<CancellationToken>());
        await context.Calibration.Received(1).ApplyAsync(new CalibrationFactors(100, 100), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Start_ShortTimeAndFewRows_ShowsProcedureNotesWithoutBlocking()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2);
        context.Page.GateSecondsText = "5";

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Contains("120 s", context.Page.ProcedureNotesText, StringComparison.Ordinal);
        Assert.Contains("4 repeticiones", context.Page.ProcedureNotesText, StringComparison.Ordinal);
        Assert.True(context.Page.IsFinished);
    }

    [Fact]
    public async Task Start_LiveProgress_UpdatesRunningRowAndKeepsSessionAlive()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        SeriesRowViewModel? observed = null;
        long? livePulses = null;
        using var context = new WizardTestContext(acquirer);
        acquirer.Enqueue((progress, _) =>
        {
            progress!(new RowProgress(1_250, 1_260, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(115)));
            observed = context.Page.Rows[0];
            livePulses = observed.ReferencePulses;
            return Task.FromResult(ScriptedRowAcquirer.NormalRow);
        });
        context.FillValidSettings(rows: 1);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(1_250, livePulses);
        Assert.Equal(30_000, observed!.ReferencePulses);
        context.Session.Received().RecordActivity();
    }

    [Fact]
    public async Task Start_CommunicationFailsMidSeries_RowBecomesInvalid_UserIsWarned_AndAppKeepsWorking()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.Enqueue(ScriptedRowAcquirer.CommunicationFailure);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 3);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(SeriesRowStatus.Completed, context.Page.Rows[0].Status);
        Assert.Equal(SeriesRowStatus.Invalid, context.Page.Rows[1].Status);
        Assert.Contains("cable desconectado", context.Page.Rows[1].Note, StringComparison.Ordinal);
        Assert.Equal(SeriesRowStatus.Pending, context.Page.Rows[2].Status);
        Assert.False(context.Page.IsMeasuring);
        Assert.False(context.Page.IsFinished);
        context.Dialogs.Received(1).ShowMessage("Falla de comunicación con el FCA3100", Arg.Is<string>(text => text.Contains("fila 2", StringComparison.Ordinal)), DialogKind.Error);

        // Al volver a iniciar se repite la fila inválida y se sigue con las pendientes.
        await context.Page.StartCommand.ExecuteAsync(null);
        Assert.All(context.Page.Rows, row => Assert.Equal(SeriesRowStatus.Completed, row.Status));
        Assert.Equal(4, acquirer.Calls);
    }

    [Fact]
    public async Task Start_NoPulsesOnOneInput_RowIsInvalidAndExplainsWhich()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow with { UnderTestPulses = 0 });
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 2);

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(SeriesRowStatus.Invalid, context.Page.Rows[0].Status);
        Assert.Contains("entrada B", context.Page.Rows[0].Note, StringComparison.Ordinal);
        Assert.Equal(1, acquirer.Calls);
    }

    [Fact]
    public async Task Stop_DiscardsTheRowInProgress_AndStartContinuesFromTheFirstPendingRow()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 3);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(2);
        Assert.True(context.Page.Rows[1].IsRunning);

        // Act
        context.Page.StopCommand.Execute(null);
        await measuring;

        // Assert
        Assert.Equal(SeriesRowStatus.Completed, context.Page.Rows[0].Status);
        Assert.Equal(SeriesRowStatus.Pending, context.Page.Rows[1].Status);
        Assert.Null(context.Page.Rows[1].ReferencePulses);
        Assert.Contains("Se descartó la fila 2", context.Page.StatusText, StringComparison.Ordinal);
        Assert.False(context.Page.IsFinished);

        await context.Page.StartCommand.ExecuteAsync(null);
        Assert.Equal(4, acquirer.Calls);
        Assert.All(context.Page.Rows, row => Assert.Equal(SeriesRowStatus.Completed, row.Status));
    }

    [Fact]
    public async Task Finish_AfterConfirmation_ClosesTheSeriesWithCompletedRowsOnly()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.Enqueue(ScriptedRowAcquirer.CommunicationFailure);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 4);
        await context.Page.StartCommand.ExecuteAsync(null);
        Assert.True(context.Page.FinishCommand.CanExecute(null));

        // Act
        await context.Page.FinishCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).Confirm("Terminar la medición", Arg.Any<string>(), "Terminar", "Seguir midiendo", false);
        Assert.Single(context.Page.Rows);
        Assert.True(context.Page.IsFinished);
        Assert.False(context.Page.StartCommand.CanExecute(null));
        context.Dialogs.Received(1).ShowMessage("Medición finalizada", Arg.Any<string>());
    }

    [Fact]
    public async Task Finish_WhileMeasuring_StopsDiscardsCurrentRowAndCloses()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 3);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(2);

        // Act
        await context.Page.FinishCommand.ExecuteAsync(null);
        await measuring;

        // Assert
        Assert.Single(context.Page.Rows);
        Assert.True(context.Page.IsFinished);
        Assert.False(context.Page.IsMeasuring);
    }

    [Fact]
    public async Task Finish_UserCancels_KeepsTheTable()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.EnqueueResult(ScriptedRowAcquirer.NormalRow);
        acquirer.Enqueue(ScriptedRowAcquirer.CommunicationFailure);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 3);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        // Act
        await context.Page.FinishCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(3, context.Page.Rows.Count);
        Assert.False(context.Page.IsFinished);
    }

    [Fact]
    public async Task Reset_AsksDestructiveConfirmation_ThenClearsTableAndDraft()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 3);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).Confirm("Restablecer la tabla", Arg.Any<string>(), "Restablecer", "Cancelar", true);
        Assert.Equal(3, context.Page.Rows.Count);
        Assert.All(context.Page.Rows, row => Assert.Equal(SeriesRowStatus.Pending, row.Status));
        Assert.False(context.Page.IsFinished);
        Assert.True(context.Page.CanEditSettings);
        await context.DraftStore.Received(1).DeleteAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Reset_UserCancels_KeepsMeasuredRows()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Dialogs.Confirm(default!, default!, default!, default!, default).ReturnsForAnyArgs(false);

        // Act
        await context.Page.ResetCommand.ExecuteAsync(null);

        // Assert
        Assert.All(context.Page.Rows, row => Assert.True(row.IsCompleted));
        await context.DraftStore.DidNotReceiveWithAnyArgs().DeleteAsync(default);
    }

    [Fact]
    public async Task ValidateForNext_MissingManualData_ListsRowsAndFields()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        context.Page.ReferenceDensityText = "";
        context.Page.Rows[1].UnderTestPressureText = "abc";

        // Act
        IReadOnlyList<string> problems = context.Page.ValidateForNext();

        // Assert
        Assert.Equal(2, problems.Count);
        Assert.Contains("densidad del patrón", problems[0], StringComparison.Ordinal);
        Assert.StartsWith("Fila 2:", problems[1], StringComparison.Ordinal);
        Assert.Contains("Presión IBP", problems[1], StringComparison.Ordinal);
        Assert.True(context.Page.Rows[1].UnderTestPressureInvalid);
    }

    [Fact]
    public void Method_NewSeries_IsVolumeVolume()
    {
        using var context = new WizardTestContext();

        Assert.Equal(CalibrationMethod.VolumeVolume, context.Page.Method);
        Assert.False(context.Page.IsMassVolume);
    }

    [Theory]
    [InlineData("998,2", null)]
    [InlineData("998.2", null)]
    [InlineData("", null)]
    [InlineData("12", "kg/m³")]
    [InlineData("abc", "kg/m³")]
    public void ReferenceDensityError_ShowsOnlyForWrittenInvalidValues(string typed, string? expectedFragment)
    {
        using var context = new WizardTestContext();

        context.Page.ReferenceDensityText = typed;

        if (expectedFragment is null)
        {
            Assert.Null(context.Page.ReferenceDensityError);
        }
        else
        {
            Assert.Contains(expectedFragment, context.Page.ReferenceDensityError, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task ReferenceDensity_TypedAfterMeasuring_IsAutosavedInTheSeriesNotInTheRows()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.DraftStore.ClearReceivedCalls();

        // Act
        context.Page.ReferenceDensityText = "997,5";

        // Assert
        await context.DraftStore.Received(1).SaveAsync(Arg.Is<CalibrationDocument>(doc => doc.Points[0].ReferenceDensity == 997.5), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ValidateForNext_CompleteSeries_IsEmpty()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2, CalibrationMethod.MassVolume);
        await context.Page.StartCommand.ExecuteAsync(null);

        // Act
        context.FillManualData();

        // Assert
        Assert.Empty(context.Page.ValidateForNext());
        await context.DraftStore.Received().SaveAsync(Arg.Is<CalibrationDocument>(doc => doc.Points[0].ReferenceDensity == 998.2), Arg.Any<CancellationToken>());
    }

    [Fact]
    public void ValidateForNext_NothingMeasured_AsksToStart()
    {
        using var context = new WizardTestContext();

        string problem = Assert.Single(context.Page.ValidateForNext());

        Assert.Contains("Iniciar", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_UserPicksFile_ExportsTableWithHeader()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 2);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\serie.csv");

        // Act
        await context.Page.ExportCommand.ExecuteAsync(null);

        // Assert
        context.Files.Received(1).PickSavePath(Arg.Any<string>(), Arg.Is<IReadOnlyList<FileTypeOption>>(types =>
            types.Any(type => type.Extension == ".xlsx") && types.Any(type => type.Extension == ".csv")));
        await context.Exporter.Received(1).ExportSeriesAsync(
            Arg.Is<CalibrationDocument>(doc => doc.Points.Count == 1 && doc.Points[0].Rows.Count == 2),
            Arg.Is<ExportHeader>(header => header.UserName == "ana" && header.InstrumentText!.Contains("SIM00001", StringComparison.Ordinal)),
            Arg.Is<IReadOnlyList<CounterExportInfo>>(counters => counters.Count == 1 && counters[0].Counter == CounterKind.Fca3100),
            @"C:\temp\serie.csv",
            Arg.Any<CancellationToken>());
        context.Dialogs.Received(1).ShowMessage("Tabla exportada", Arg.Any<string>());
    }

    [Fact]
    public async Task Export_FileLocked_ShowsFriendlyError()
    {
        // Arrange
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\serie.xlsx");
        context.Exporter.ExportSeriesAsync(default!, default!, default!, default!, default).ReturnsForAnyArgs(Task.FromException(new IOException("bloqueado")));

        // Act
        await context.Page.ExportCommand.ExecuteAsync(null);

        // Assert
        context.Dialogs.Received(1).ShowMessage("No se pudo exportar", Arg.Is<string>(text => text.Contains("Excel", StringComparison.Ordinal)), DialogKind.Error);
    }

    [Fact]
    public async Task Export_UserCancelsDialog_DoesNothing()
    {
        using var context = new WizardTestContext();
        context.FillValidSettings(rows: 1);
        await context.Page.StartCommand.ExecuteAsync(null);

        await context.Page.ExportCommand.ExecuteAsync(null);

        await context.Exporter.DidNotReceiveWithAnyArgs().ExportSeriesAsync(default!, default!, default!, default!, default);
    }

    [Fact]
    public void Export_BeforeAnyMeasurement_IsDisabled()
    {
        using var context = new WizardTestContext();

        Assert.False(context.Page.ExportCommand.CanExecute(null));
    }

    [Fact]
    public async Task Load_DraftWithMeasuredRows_IsRestoredAndLocksSettings()
    {
        // Arrange
        using var context = new WizardTestContext();
        SeriesDocument draft = SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 2);
        draft = draft with { Rows = [.. draft.Rows, SeriesTestData.PendingRow(3)], IsFinished = false, Settings = draft.Settings with { RowCount = 3 } };
        context.DraftStore.LoadAsync(default).ReturnsForAnyArgs(CalibrationDocument.FromSeries(draft));

        // Act
        await context.Page.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(3, context.Page.Rows.Count);
        Assert.Equal(2, context.Page.CompletedCount);
        Assert.Equal(CalibrationMethod.MassVolume, context.Page.Method);
        Assert.False(context.Page.CanEditSettings);
        Assert.Contains("Se recuperó", context.Page.InfoText, StringComparison.Ordinal);
        Assert.Equal("998,2", context.Page.ReferenceDensityText.Replace('.', ','));
    }

    [Fact]
    public async Task Sequence_WithSimulatorAndFakeClock_FillsTheTableFromTheCounter()
    {
        // Arrange: FCA3100 simulado (250 Hz / 252 Hz) y reloj falso que avanza con cada espera.
        var clock = new ManualTimeProvider { AutoAdvanceTimers = true };
        var factory = new SimulatedFca3100TransportFactory(clock);
        using var client = new Fca3100Client(
            factory,
            Options.Create(new Fca3100Options { TimeoutMilliseconds = 1000, ConnectAttempts = 1, TestGateMilliseconds = 50 }),
            clock,
            Substitute.For<IAuditLog>(),
            Substitute.For<ISessionService>(),
            NullLogger<Fca3100Client>.Instance);
        await client.ConnectAsync(SimulatedFca3100Transport.SimulatedResource);
        await client.ArmAsync(Fca3100Settings.Default);
        using var context = new WizardTestContext(new MultiCounterRowAcquirer([new Fca3100PulseCounter(client, client, clock)], clock), client);
        context.FillValidSettings(rows: 2);
        context.Page.GateSecondsText = "2";

        // Act
        await context.Page.StartCommand.ExecuteAsync(null);

        // Assert
        Assert.All(context.Page.Rows, row =>
        {
            Assert.Equal(SeriesRowStatus.Completed, row.Status);
            Assert.Equal(500, row.ReferencePulses);
            Assert.Equal(504, row.UnderTestPulses);
            Assert.Equal(250, row.ReferenceFrequencyHz!.Value, 6);
            Assert.Equal(252, row.UnderTestFrequencyHz!.Value, 6);
            Assert.Equal(150, row.ReferenceFlow!.Value, 9);   // (500/100)/2 s·60
            Assert.Equal(2, row.GateSeconds, 9);
        });
        Assert.True(context.Page.IsFinished);
    }
}
