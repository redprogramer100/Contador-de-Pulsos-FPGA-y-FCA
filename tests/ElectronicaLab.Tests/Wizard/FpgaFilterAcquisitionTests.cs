using System.ComponentModel;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>Página de adquisición: aviso de límite del filtro de ruido del FPGA y traza de su configuración en el borrador.</summary>
public sealed class FpgaFilterAcquisitionTests
{
    [Fact]
    public void FilterWarning_OnlyShownWhenMeasuringWithTheFpga()
    {
        using var context = new WizardTestContext();
        context.FilterLimitMonitor.Report(FpgaCounterSettings.Default, 2e6, null);

        Assert.Null(context.Page.FilterLimitWarningText);
        Assert.False(context.Page.HasFilterLimitWarning);

        context.Page.SelectedCounterSelection = CounterSelection.Fpga;

        Assert.True(context.Page.HasFilterLimitWarning);
        Assert.Contains("Patrón (C1)", context.Page.FilterLimitWarningText, StringComparison.Ordinal);
    }

    [Fact]
    public void FilterWarning_ChangeInTheMonitor_NotifiesTheView()
    {
        using var context = new WizardTestContext();
        context.Page.SelectedCounterSelection = CounterSelection.Both;
        var changed = new List<string?>();
        ((INotifyPropertyChanged)context.Page).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        context.FilterLimitMonitor.Report(FpgaCounterSettings.Default, null, 2e6);
        context.FilterLimitMonitor.Clear();

        Assert.Equal(2, changed.Count(name => name == nameof(context.Page.FilterLimitWarningText)));
        Assert.Null(context.Page.FilterLimitWarningText);
    }

    [Fact]
    public async Task FilterWarning_DoesNotBlockStart()
    {
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        context.Page.SelectedCounterSelection = CounterSelection.Fpga;
        context.FillValidSettings(rows: 1);
        context.FilterLimitMonitor.Report(FpgaCounterSettings.Default, 2e6, 2e6);

        await context.Page.StartCommand.ExecuteAsync(null);

        Assert.Single(acquirer.Requests);
    }

    [Fact]
    public async Task Start_WithFpga_SavesItsConfigurationInTheDraft()
    {
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        context.Page.SelectedCounterSelection = CounterSelection.Fpga;
        context.FillValidSettings(rows: 1);

        await context.Page.StartCommand.ExecuteAsync(null);

        FpgaMeasurementTrace trace = Assert.Single(context.Page.CurrentDocument!.FpgaConfigurations);
        Assert.True(trace.SameAs(FpgaMeasurementTrace.From(FpgaCounterSettings.Default)));
        await context.DraftStore.Received().SaveAsync(
            Arg.Is<CalibrationDocument>(document => document.FpgaConfigurations.Count == 1 && document.FpgaConfigurations[0].Reference.FilterCycles == 20),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Start_FcaOnly_SavesNoFpgaConfiguration()
    {
        var acquirer = new ScriptedRowAcquirer();
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 1);

        await context.Page.StartCommand.ExecuteAsync(null);

        Assert.Equal([CounterKind.Fca3100], Assert.Single(acquirer.Requests));
        Assert.Empty(context.Page.CurrentDocument!.FpgaConfigurations);
    }
}
