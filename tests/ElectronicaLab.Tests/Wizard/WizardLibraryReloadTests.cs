using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.ViewModels.Wizard;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>Al guardar la biblioteca en «Configuración de patrones», el asistente la recarga y recalcula los pasos 2 y 3.</summary>
public sealed class WizardLibraryReloadTests
{
    [Fact]
    public async Task LibraryChanged_OnStepTwo_ReloadsAndRecalculatesWithTheSameRows()
    {
        // Arrange
        using var context = new WizardTestContext();
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.FillValidSettings(rows: 4);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();
        await wizard.NextCommand.ExecuteAsync(null);
        CalibrationOutcome before = wizard.Results.Outcome!;
        string standardCode = wizard.Workspace.Inputs!.StandardCode;
        CalibrationDocument calibrationBefore = wizard.Workspace.Calibration!;

        BibliotecaInstrumentos edited = BibliotecaInstrumentos.PorDefecto();
        edited.BuscarPatron(standardCode)!.Coeficientes[0] += 0.01;
        context.Library.LoadAsync(default).ReturnsForAnyArgs(_ => new InstrumentLibraryLoadResult(edited.Clonar(), InstrumentLibraryOrigin.File, []));

        // Act
        context.Library.LibraryChanged += Raise.EventWith(context.Library, new InstrumentLibraryChangedEventArgs([]));

        // Assert
        await context.Library.ReceivedWithAnyArgs(2).LoadAsync(default);
        CalibrationOutcome after = wizard.Results.Outcome!;
        Assert.NotEqual(before.MeterFactor, after.MeterFactor);
        Assert.Same(calibrationBefore, wizard.Workspace.Calibration);
        Assert.Equal(before.Rows.Select(row => row.ReferenceFlow), after.Rows.Select(row => row.ReferenceFlow));
        Assert.Equal(standardCode, wizard.Results.SelectedStandard?.Code);
    }

    [Fact]
    public async Task LibraryChanged_BeforeStepTwo_DoesNotLoadTheLibraryYet()
    {
        using var context = new WizardTestContext();
        CalibrationWizardViewModel wizard = context.CreateWizard();

        context.Library.LibraryChanged += Raise.EventWith(context.Library, new InstrumentLibraryChangedEventArgs([]));

        await context.Library.DidNotReceiveWithAnyArgs().LoadAsync(default);
        Assert.Null(wizard.Workspace.Library);
    }

    [Fact]
    public void Dispose_UnsubscribesFromLibraryChanges()
    {
        using var context = new WizardTestContext();
        CalibrationWizardViewModel wizard = context.CreateWizard();

        wizard.Dispose();
        context.Dispatcher.ClearReceivedCalls();
        context.Library.LibraryChanged += Raise.EventWith(context.Library, new InstrumentLibraryChangedEventArgs([]));

        context.Dispatcher.DidNotReceiveWithAnyArgs().Post(default!);
    }
}
