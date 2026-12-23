using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Wizard;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>Asistente por pasos: validación de «Siguiente», MF y error (página 2) e incertidumbre (página 3).</summary>
public sealed class CalibrationWizardViewModelTests
{
    private static async Task<(WizardTestContext Context, CalibrationWizardViewModel Wizard)> MeasuredAsync(CalibrationMethod method = CalibrationMethod.VolumeVolume, int rows = 4)
    {
        var context = new WizardTestContext();
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.FillValidSettings(rows, method);
        await context.Page.StartCommand.ExecuteAsync(null);
        return (context, wizard);
    }

    [Fact]
    public void Starts_OnStepOne_WithThreeSteps()
    {
        using var context = new WizardTestContext();
        CalibrationWizardViewModel wizard = context.CreateWizard();

        Assert.Equal(1, wizard.CurrentStep);
        Assert.Equal(["Conexión y adquisición", "MF y error", "Incertidumbre"], wizard.Steps.Select(step => step.Title));
        Assert.True(wizard.Steps[0].IsCurrent);
        Assert.False(wizard.PreviousCommand.CanExecute(null));
        Assert.False(wizard.IsNavigationVisible);
    }

    [Fact]
    public async Task Next_WithMissingManualData_WarnsWhatIsMissing_AndStaysOnStepOne()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync(rows: 2);
        using WizardTestContext disposable = context;

        // Act
        await wizard.NextCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(1, wizard.CurrentStep);
        context.Dialogs.Received(1).ShowMessage(
            "Faltan datos para continuar",
            Arg.Is<string>(text => text.Contains("Fila 1:", StringComparison.Ordinal) && text.Contains("Fila 2:", StringComparison.Ordinal) && text.Contains("Temperatura patrón", StringComparison.Ordinal)),
            DialogKind.Warning);
    }

    [Fact]
    public async Task Next_WhileMeasuring_IsDisabled()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.FillValidSettings(rows: 1);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(1);

        // Act
        bool canGoNext = wizard.NextCommand.CanExecute(null);

        // Assert
        Assert.False(canGoNext);
        context.Page.StopCommand.Execute(null);
        await measuring;
        Assert.True(wizard.NextCommand.CanExecute(null));
    }

    [Theory]
    [InlineData(CalibrationMethod.VolumeVolume)]
    [InlineData(CalibrationMethod.MassVolume)]
    public async Task Next_CompleteSeries_ShowsMfAndErrorAsOneMinusMfTimes100(CalibrationMethod method)
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync(method);
        using WizardTestContext disposable = context;
        context.FillManualData();

        // Act
        await wizard.NextCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(2, wizard.CurrentStep);
        Assert.IsType<ResultsPageViewModel>(wizard.CurrentPage);
        Assert.True(wizard.Steps[0].IsDone);
        ResultsPageViewModel results = wizard.Results;
        Assert.NotEmpty(results.Standards);
        Assert.NotNull(results.SelectedStandard);
        Assert.Equal(4, results.RowResults.Count);
        Assert.All(results.RowResults, row => Assert.Equal((1 - row.MeterFactor) * 100, row.ErrorPercent, 9));
        Assert.Equal((1 - results.Outcome!.MeterFactor) * 100, results.Outcome.ErrorPercent, 9);
        Assert.True(results.Outcome.Statistics.StdMeterFactor >= 0);
        Assert.True(wizard.IsFooterNextVisible);
    }

    [Fact]
    public async Task Results_ChoosingAnotherStandard_Recalculates()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        CalibrationOutcome before = wizard.Results.Outcome!;
        InstrumentOption other = wizard.Results.Standards.First(option => option.Code != wizard.Results.SelectedStandard!.Code);

        // Act
        wizard.Results.SelectedStandard = other;

        // Assert
        Assert.Equal(other.Code, wizard.Workspace.Inputs!.StandardCode);
        Assert.NotSame(before, wizard.Results.Outcome);
    }

    [Fact]
    public async Task Next_FromResults_ShowsUncertaintyBudgetAndResultWithU()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);

        // Act
        await wizard.NextCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(3, wizard.CurrentStep);
        Assert.True(wizard.IsLastStep);
        Assert.False(wizard.IsFooterNextVisible);
        UncertaintyPageViewModel page = wizard.Uncertainty;
        Assert.NotEmpty(page.Budget);
        Assert.NotEmpty(page.TemperatureSensors);
        Assert.NotEmpty(page.PressureSensors);
        Assert.NotNull(page.ReferenceTemperatureSensor);
        Assert.Contains("±", page.MeterFactorResultText, StringComparison.Ordinal);
        Assert.Contains("±", page.ErrorResultText, StringComparison.Ordinal);
        Assert.Equal(2, page.Totals!.FactorCobertura);
    }

    [Fact]
    public async Task Uncertainty_InvalidAmbient_ShowsErrorAndKeepsLastResult()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        CalibrationOutcome before = wizard.Workspace.Outcome!;

        // Act
        wizard.Uncertainty.InitialTemperatureText = "21";
        wizard.Uncertainty.InitialHumidityText = "150";

        // Assert
        Assert.Contains("al inicio", wizard.Uncertainty.InputErrorText, StringComparison.Ordinal);
        Assert.Same(before, wizard.Workspace.Outcome);
    }

    [Fact]
    public async Task Uncertainty_ValidAmbientAndCoverage_Recalculates()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);

        // Act
        wizard.Uncertainty.InitialTemperatureText = "21,5";
        wizard.Uncertainty.InitialHumidityText = "45";
        wizard.Uncertainty.InitialPressureText = "650";
        wizard.Uncertainty.CoverageFactorText = "2,5";

        // Assert
        Assert.Null(wizard.Uncertainty.InputErrorText);
        Assert.Equal(650, wizard.Workspace.Calibration!.Points[0].AmbientInitial!.PressureHectopascal);
        Assert.Equal(650, wizard.Workspace.SelectedPoint!.Inputs.AmbientInitial!.PressureHectopascal);
        Assert.Equal(650, context.Page.Points[0].AmbientInitial!.PressureHectopascal);
        Assert.Equal(2.5, wizard.Uncertainty.Totals!.FactorCobertura);
    }

    [Fact]
    public async Task Uncertainty_Export_WritesResultsWorkbook()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        await wizard.NextCommand.ExecuteAsync(null);
        context.Files.PickSavePath(default!, default!).ReturnsForAnyArgs(@"C:\temp\resultado.xlsx");

        // Act
        await wizard.Uncertainty.ExportCommand.ExecuteAsync(null);

        // Assert
        await context.Exporter.Received(1).ExportResultsAsync(
            Arg.Is<CalibrationResultsExport>(results => results.Calculations.Count == 1 && results.Calculations[0].Points.Count == 1 && results.Calculations[0].Points[0].IsValid && results.Comparison == null),
            @"C:\temp\resultado.xlsx", Arg.Any<CancellationToken>());
        context.Dialogs.Received(1).ShowMessage("Resultados exportados", Arg.Any<string>());
    }

    [Fact]
    public async Task Uncertainty_ExpiredStandard_WarningIsVisible()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        wizard.Results.SelectedStandard = wizard.Results.Standards.First(option => option.Code == "FL PR 03 V");

        // Act
        await wizard.NextCommand.ExecuteAsync(null);

        // Assert
        Assert.True(wizard.Results.IsStandardExpired);
        Assert.True(wizard.Uncertainty.HasWarnings);
        Assert.Contains(wizard.Uncertainty.Warnings, warning => warning.Contains("FL PR 03 V", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Previous_ReturnsToMeasurements_KeepingTheTable()
    {
        // Arrange
        (WizardTestContext context, CalibrationWizardViewModel wizard) = await MeasuredAsync();
        using WizardTestContext disposable = context;
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);

        // Act
        wizard.PreviousCommand.Execute(null);

        // Assert
        Assert.Equal(1, wizard.CurrentStep);
        Assert.Same(context.Page, wizard.CurrentPage);
        Assert.Equal(4, context.Page.CompletedCount);
    }
}
