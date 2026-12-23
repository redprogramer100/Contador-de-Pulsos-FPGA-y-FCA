using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Tests.Wizard;

namespace ElectronicaLab.Tests.Qa.Iteration2;

/// <summary>
/// QA iteración 2: los atajos F5/F6 de <c>MeasurementPanelWindow</c> están enlazados a la ventana entera, no a la página 1.
/// Se comprueba que en los pasos 2 y 3 los comandos que enlazan están deshabilitados, y que un aviso de biblioteca
/// cambiada durante una medición no la interrumpe.
/// </summary>
public sealed class WizardShortcutsQaTests
{
    [Fact]
    public async Task StartAndStop_OnStepsTwoAndThree_CannotExecute()
    {
        // Arrange: serie completa de 4 filas y paso 2.
        using var context = new WizardTestContext();
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.FillValidSettings(4, CalibrationMethod.VolumeVolume);
        await context.Page.StartCommand.ExecuteAsync(null);
        context.FillManualData();

        // Act
        await wizard.NextCommand.ExecuteAsync(null);
        bool startOnTwo = context.Page.StartCommand.CanExecute(null);
        bool stopOnTwo = context.Page.StopCommand.CanExecute(null);
        await wizard.NextCommand.ExecuteAsync(null);
        bool startOnThree = context.Page.StartCommand.CanExecute(null);

        // Assert: F5/F6 no hacen nada fuera del paso 1.
        Assert.Equal(3, wizard.CurrentStep);
        Assert.False(startOnTwo);
        Assert.False(stopOnTwo);
        Assert.False(startOnThree);
    }

    [Fact]
    public async Task LibraryChanged_WhileMeasuring_DoesNotInterruptTheMeasurement()
    {
        // Arrange: la segunda fila queda «midiendo» hasta que la prueba la libera.
        var release = new TaskCompletionSource<RowAcquisition>(TaskCreationOptions.RunContinuationsAsynchronously);
        IMultiCounterRowAcquirer acquirer = Substitute.For<IMultiCounterRowAcquirer>();
        int calls = 0;
        acquirer.AcquireAsync(default!, default, default, default).ReturnsForAnyArgs(async _ =>
        {
            RowAcquisition row = ++calls == 2 ? await release.Task : new RowAcquisition(30_000, 30_090, TimeSpan.FromSeconds(120), 250, 250.75);
            return new MultiCounterRowAcquisition([ScriptedRowAcquirer.Success(CounterKind.Fca3100, row)], null);
        });
        using var context = new WizardTestContext(acquirer);
        CalibrationWizardViewModel wizard = context.CreateWizard();
        context.FillValidSettings(3, CalibrationMethod.VolumeVolume);
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);

        // Act: alguien guarda la biblioteca desde «Configuración de patrones».
        Exception? error = Record.Exception(() =>
            context.Library.LibraryChanged += Raise.EventWith(context.Library, new InstrumentLibraryChangedEventArgs([])));
        bool stillMeasuring = context.Page.IsMeasuring;
        release.SetResult(new RowAcquisition(30_000, 30_090, TimeSpan.FromSeconds(120), 250, 250.75));
        await measuring;

        // Assert
        Assert.Null(error);
        Assert.True(stillMeasuring);
        Assert.Equal(1, wizard.CurrentStep);
        Assert.Equal(3, context.Page.Rows.Count(row => row.IsCompleted));
    }
}
