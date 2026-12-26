using System.Globalization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Tests.Instruments.Fpga;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.Qa.Iteration7;

/// <summary>
/// QA7: «Restaurar configuración de la placa» y el cierre del panel durante «Probar filtro» (QA6-004/005/007), con el
/// cliente real sobre el simulador v1.3. Nunca se abre un puerto real.
/// </summary>
public sealed class Qa7PanelRestoreTests : IDisposable
{
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private readonly FpgaTestRig _rig = new();
    private readonly IFpgaCounterSettingsStore _store = Substitute.For<IFpgaCounterSettingsStore>();
    private readonly IInstrumentSettingsAudit _audit = Substitute.For<IInstrumentSettingsAudit>();
    private readonly IUiDispatcher _dispatcher = Substitute.For<IUiDispatcher>();
    private readonly FpgaFilterTestHistory _history;

    /// <summary>Configuración en uso: filtros distintos y factor ppm −16 (como la placa real).</summary>
    private static readonly FpgaCounterSettings InUse = FpgaCounterSettings.Default with
    {
        Reference = FpgaCounterSettings.Default.Reference with { FilterCycles = 50 },
        UnderTest = FpgaCounterSettings.Default.UnderTest with { FilterCycles = 100 },
        TimeBaseCorrectionPpm = -16,
    };

    public Qa7PanelRestoreTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("es-ES");
        _store.LoadAsync(default).ReturnsForAnyArgs(InUse);
        _dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        _history = new FpgaFilterTestHistory(_rig.Clock);
    }

    public void Dispose()
    {
        _rig.Dispose();
        CultureInfo.CurrentCulture = _previousCulture;
    }

    [Fact]
    public async Task RestoreBoard_WhenThePanelCouldNotReadFpgaJson_DoesNotReplaceTheConfigurationInUse()
    {
        // Arrange: se conectó con la configuración en uso; al reabrir el panel fpga.json no se puede leer (bloqueado por
        // otro proceso): el panel cae a los valores por defecto, pero la placa y AppliedSettings siguen con lo de antes.
        using (FpgaConnectionViewModel first = NewPanel())
        {
            await ConnectAsync(first);
        }

        _store.LoadAsync(default).ReturnsForAnyArgs<FpgaCounterSettings>(_ => throw new IOException("bloqueado"));
        using FpgaConnectionViewModel panel = NewPanel();
        await panel.LoadCommand.ExecuteAsync(null);

        // Act
        await panel.RestoreBoardCommand.ExecuteAsync(null);

        // Assert: «restaurar» no debe cambiar el filtro ni el factor ppm con que se mide (ni hacerlo sin auditar el ppm)
        Assert.Equal(-16, _rig.Client.AppliedSettings!.TimeBaseCorrectionPpm);
        Assert.Equal(50, _rig.Transport.FilterOf(1));
        Assert.Equal(100, _rig.Transport.FilterOf(2));
    }

    [Fact]
    public async Task RestoreBoard_AndFilterTest_RestoreTheSameConfiguration()
    {
        // Arrange: el guardado en disco falla después de aplicar el cambio en la placa (disco lleno / sin permisos)
        using FpgaConnectionViewModel panel = NewPanel();
        await ConnectAsync(panel);
        _store.SaveAsync(default!, default).ReturnsForAnyArgs<Task>(_ => throw new IOException("disco lleno"));
        panel.ReferenceFilterNs = "1000";
        await panel.SaveSettingsCommand.ExecuteAsync(null);
        Assert.NotNull(panel.ErrorMessage);
        FpgaCounterSettings applied = _rig.Client.AppliedSettings!;

        // Act
        await panel.RestoreBoardCommand.ExecuteAsync(null);

        // Assert: «Probar filtro» restaura AppliedSettings; «Restaurar» debería dejar lo mismo (hoy usa lo leído del disco)
        Assert.Equal(applied.Reference.FilterCycles, _rig.Transport.FilterOf(1));
    }

    [Fact]
    public async Task CanClose_IsFalseOnlyWhileTheFilterTestRuns()
    {
        // Arrange
        using FpgaConnectionViewModel panel = NewPanel();
        await ConnectAsync(panel);
        Assert.True(panel.CanClose);

        // Act
        Task run = panel.RunFilterTestCommand.ExecuteAsync(null);
        await WaitForGateAsync(1);
        bool whileRunning = panel.CanClose;
        panel.CancelCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert: bloqueado durante la prueba, libre al cancelar, y la placa restaurada
        Assert.False(whileRunning);
        Assert.True(panel.CanClose);
        Assert.Contains("Se restauró la configuración guardada", panel.FilterTestResultText, StringComparison.Ordinal);
        Assert.Equal(3, _rig.Transport.SourceOf(2));
    }

    [Fact]
    public async Task CanClose_RestoreBoardInProgress_DoesNotBlockClosing_ButRestoreIsNotCancelledByDispose()
    {
        // Arrange: latencia para cerrar el panel a mitad de la restauración
        using FpgaConnectionViewModel panel = NewPanel();
        await ConnectAsync(panel);
        await _rig.Client.ApplyChannelAsync(InUse.UnderTest with { Source = 1 });
        _rig.Transport.ResponseLatency = TimeSpan.FromMilliseconds(40);

        // Act
        Task restore = panel.RestoreBoardCommand.ExecuteAsync(null);
        await FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Any(command => command.StartsWith("CH:SRC 1", StringComparison.Ordinal)), "empieza la restauración");
        panel.Dispose();
        await restore.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert: la restauración no usa el token del panel: termina y la placa queda bien
        Assert.Equal(3, _rig.Transport.SourceOf(2));
    }

    [Fact]
    public void FilterTestTarget_NotConnected_UsesTheSavedSettings()
    {
        using FpgaConnectionViewModel panel = NewPanel();

        Assert.StartsWith("Se probará el filtro guardado: patrón 200 ns, IBP 200 ns.", panel.FilterTestTargetText, StringComparison.Ordinal);
    }

    private FpgaConnectionViewModel NewPanel() =>
        new(_rig.Client, _store, _audit, _dispatcher, NullLogger<FpgaConnectionViewModel>.Instance, new FpgaFilterLimitMonitor(), _history);

    private static async Task ConnectAsync(FpgaConnectionViewModel panel)
    {
        await panel.LoadCommand.ExecuteAsync(null);
        await panel.RefreshPortsCommand.ExecuteAsync(null);
        await panel.ConnectCommand.ExecuteAsync(null);
        Assert.True(panel.IsConnected, panel.ErrorMessage);
    }

    private Task WaitForGateAsync(int count) =>
        FpgaTestRig.WaitUntilAsync(() => _rig.Transport.Received.Count(command => command.StartsWith("GATE ", StringComparison.Ordinal)) >= count, $"se abre la compuerta {count}");
}
