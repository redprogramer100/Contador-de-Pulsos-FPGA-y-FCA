using System.ComponentModel;
using ElectronicaLab.Application.Authentication;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Desktop.ViewModels.Wizard;
using ElectronicaLab.Domain.Identity;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Serial;
using ElectronicaLab.Tests.Instruments.Fpga;
using ElectronicaLab.Tests.Series;
using ElectronicaLab.Tests.TestDoubles;
using ElectronicaLab.Tests.Wizard;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.Qa.Iteration4;

/// <summary>
/// Correcciones de lógica de QA iteración 4: COM11 en el panel del FCA3100 (QA4-001), diálogos de conexión bloqueados durante
/// la medición (QA4-002), aviso de simulación por contador (QA4-004), veredicto de validación como valor (QA4-005), mensaje
/// obsoleto del panel FPGA (QA4-006) y un solo <c>*IDN?</c> a un equipo mudo (QA4-008). Sin puertos reales.
/// </summary>
public sealed class Qa4LogicFixesTests
{
    private const string TektronixUsb = "USB0::0x0699::0x3001::C012345::INSTR";

    // ---------------------------------------------------------------- QA4-001: panel del FCA3100

    [Theory]
    [InlineData("ASRL11::INSTR")]
    [InlineData("COM11")]
    public async Task Fca3100Panel_LastResourceIsTheCnc_IsNotRestored_AndConnectStaysDisabled(string resource)
    {
        // Arrange: un almacén que (por error) devuelve la CNC como último recurso.
        (Fca3100ConnectionViewModel vm, IFca3100Client _, IFca3100SettingsStore store) = CreateFcaPanel();
        store.LoadAsync(default).ReturnsForAnyArgs(Fca3100Settings.Default with { LastResource = resource });

        // Act
        await vm.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal(string.Empty, vm.ResourceName);
        Assert.Empty(vm.Resources);
        Assert.False(vm.ConnectCommand.CanExecute(null));
        vm.Dispose();
    }

    [Fact]
    public async Task Fca3100Panel_UsbLastResource_IsOfferedInTheList()
    {
        (Fca3100ConnectionViewModel vm, _, IFca3100SettingsStore store) = CreateFcaPanel();
        store.LoadAsync(default).ReturnsForAnyArgs(Fca3100Settings.Default with { LastResource = TektronixUsb });

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(TektronixUsb, vm.ResourceName);
        Assert.Equal([TektronixUsb], vm.Resources);
        Assert.True(vm.ConnectCommand.CanExecute(null));
        vm.Dispose();
    }

    [Theory]
    [InlineData("ASRL11::INSTR")]
    [InlineData("COM11")]
    [InlineData(" " + TektronixUsb)]
    public void Fca3100Panel_ResourceThatIsNotUsbInstr_CannotConnect(string resource)
    {
        (Fca3100ConnectionViewModel vm, _, _) = CreateFcaPanel();

        vm.ResourceName = resource;

        Assert.False(vm.ConnectCommand.CanExecute(null));
        vm.Dispose();
    }

    [Fact]
    public void Fca3100Panel_SelectResource_SerialResource_IsIgnored()
    {
        (Fca3100ConnectionViewModel vm, _, _) = CreateFcaPanel();

        vm.SelectResourceCommand.Execute("ASRL11::INSTR");

        Assert.Equal(string.Empty, vm.ResourceName);
        vm.Dispose();
    }

    [Fact]
    public async Task Fca3100Panel_Search_ListsOnlyUsbInstruments_AndKeepsTheChosenOne()
    {
        // Arrange
        const string second = "USB0::0x0699::0x3001::C099999::INSTR";
        (Fca3100ConnectionViewModel vm, IFca3100Client client, _) = CreateFcaPanel();
        client.FindInstrumentsAsync(default).ReturnsForAnyArgs(["ASRL11::INSTR", TektronixUsb, second]);
        vm.SelectResourceCommand.Execute(second);

        // Act
        await vm.SearchCommand.ExecuteAsync(null);

        // Assert
        Assert.Equal([TektronixUsb, second], vm.Resources);
        Assert.Equal(second, vm.ResourceName);
        vm.Dispose();
    }

    // ---------------------------------------------------------------- QA4-002: nada de los diálogos durante la medición

    [Fact]
    public void Fca3100Panel_MeasurementInProgress_DisablesEveryAction()
    {
        // Arrange: armado y con recurso válido (todo estaría habilitado).
        (Fca3100ConnectionViewModel vm, IFca3100Client client, _) = CreateFcaPanel(InstrumentConnectionState.Armed);
        client.ResourceName.Returns(TektronixUsb);
        vm.ResourceName = TektronixUsb;
        Assert.True(vm.DisconnectCommand.CanExecute(null));

        // Act
        vm.IsMeasurementInProgress = true;

        // Assert
        Assert.False(vm.SearchCommand.CanExecute(null));
        Assert.False(vm.ConnectCommand.CanExecute(null));
        Assert.False(vm.DisconnectCommand.CanExecute(null));
        Assert.False(vm.ApplyAndArmCommand.CanExecute(null));
        Assert.False(vm.TestReadCommand.CanExecute(null));
        Assert.False(vm.RestoreDefaultsCommand.CanExecute(null));

        vm.IsMeasurementInProgress = false;
        Assert.True(vm.DisconnectCommand.CanExecute(null));
        vm.Dispose();
    }

    [Fact]
    public async Task AcquisitionPage_WhileMeasuring_ConnectionDialogsCannotOpen_AndTheCardIsLocked()
    {
        // Arrange
        var acquirer = new ScriptedRowAcquirer();
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer);
        context.FillValidSettings(rows: 1);
        Assert.True(context.Page.OpenFpgaSettingsCommand.CanExecute(null));
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(1);

        // Act: aunque se ejecuten directamente (la barra lateral lo hace), no deben abrir nada.
        bool fpgaCanOpen = context.Page.OpenFpgaSettingsCommand.CanExecute(null);
        bool fcaCanOpen = context.Page.OpenInstrumentSettingsCommand.CanExecute(null);
        context.Page.OpenFpgaSettingsCommand.Execute(null);
        await context.Page.OpenInstrumentSettingsCommand.ExecuteAsync(null);

        // Assert
        Assert.False(fpgaCanOpen);
        Assert.False(fcaCanOpen);
        context.Windows.DidNotReceiveWithAnyArgs().ShowFpgaConnectionDialog(default);
        context.Windows.DidNotReceive().ShowFca3100ConnectionDialog();
        Assert.True(context.Page.Connection.IsMeasurementInProgress);

        context.Page.StopCommand.Execute(null);
        await measuring;
        Assert.False(context.Page.Connection.IsMeasurementInProgress);
        Assert.True(context.Page.OpenFpgaSettingsCommand.CanExecute(null));
        Assert.True(context.Page.OpenInstrumentSettingsCommand.CanExecute(null));
    }

    [Fact]
    public async Task SidePanel_WhileMeasuring_CounterConnectionButtonsAreDisabled()
    {
        // Arrange
        ISessionService session = Substitute.For<ISessionService>();
        session.Current.Returns(new UserSession(Guid.NewGuid(), "ana", "ana@lab.com", UserRole.Operator, DateTimeOffset.UnixEpoch));
        var acquirer = new ScriptedRowAcquirer();
        acquirer.Enqueue(ScriptedRowAcquirer.WaitForCancellation);
        using var context = new WizardTestContext(acquirer, session: session);
        context.FillValidSettings(rows: 1);
        using var panel = new MeasurementPanelViewModel(
            session, Substitute.For<IAuthenticationService>(), Substitute.For<IWindowService>(), context.Dialogs, new StartupWarningsStore(),
            Substitute.For<IAppInfo>(), context.CreateWizard(), NullLogger<MeasurementPanelViewModel>.Instance);
        var changed = new List<object?>();
        panel.OpenFpgaConnectionCommand.CanExecuteChanged += (sender, _) => changed.Add(sender);

        // Act
        Task measuring = context.Page.StartCommand.ExecuteAsync(null);
        await acquirer.WaitUntilCalledAsync(1);

        // Assert
        Assert.NotEmpty(changed);
        Assert.False(panel.OpenFpgaConnectionCommand.CanExecute(null));
        Assert.False(panel.OpenFca3100ConnectionCommand.CanExecute(null));

        context.Page.StopCommand.Execute(null);
        await measuring;
        Assert.True(panel.OpenFpgaConnectionCommand.CanExecute(null));
        Assert.True(panel.OpenFca3100ConnectionCommand.CanExecute(null));
    }

    // ---------------------------------------------------------------- QA4-004: aviso de simulación por contador

    [Theory]
    [InlineData(CounterSelection.Fca3100, false, true, false, null)]
    [InlineData(CounterSelection.Fpga, false, true, true, "Contador FPGA en MODO SIMULACIÓN")]
    [InlineData(CounterSelection.Both, false, true, true, "Contador FPGA en MODO SIMULACIÓN")]
    [InlineData(CounterSelection.Both, true, false, true, "FCA3100 en MODO SIMULACIÓN")]
    [InlineData(CounterSelection.Both, true, true, true, "FCA3100 y contador FPGA en MODO SIMULACIÓN")]
    [InlineData(CounterSelection.Fpga, true, false, false, null)]
    public void AcquisitionPage_SimulationWarning_DependsOnTheSelectedCounters(
        CounterSelection selection, bool fcaSimulated, bool fpgaSimulated, bool expected, string? expectedStart)
    {
        // Arrange
        using var context = new WizardTestContext();
        context.Client.IsSimulated.Returns(fcaSimulated);
        context.FpgaClient.IsSimulated.Returns(fpgaSimulated);

        // Act
        context.Page.SelectedCounterSelection = selection;

        // Assert
        Assert.Equal(expected, context.Page.IsAnySimulated);
        if (expectedStart is null)
        {
            Assert.Null(context.Page.SimulationWarningText);
        }
        else
        {
            Assert.StartsWith(expectedStart, context.Page.SimulationWarningText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AcquisitionPage_ChangingTheCounter_NotifiesTheSimulationWarning()
    {
        using var context = new WizardTestContext();
        var changed = new List<string?>();
        ((INotifyPropertyChanged)context.Page).PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        context.Page.SelectedCounterSelection = CounterSelection.Fpga;

        Assert.Contains(nameof(AcquisitionPageViewModel.IsAnySimulated), changed);
        Assert.Contains(nameof(AcquisitionPageViewModel.SimulationWarningText), changed);
    }

    // ---------------------------------------------------------------- QA4-005: veredicto como valor

    [Theory]
    [InlineData(1000, CounterValidationVerdict.Passes)]
    [InlineData(1, CounterValidationVerdict.Fails)]
    public async Task Workspace_ValidationVerdict_ComesFromTheComparison_NotFromTheText(double tolerancePpm, CounterValidationVerdict expected)
    {
        // Arrange: el FPGA cuenta 3 pulsos más (≈100 ppm en el primer punto).
        var workspace = new CalibrationWorkspace(new CalibrationCalculator(), WizardTestContext.LibraryService(), new ManualTimeProvider())
        {
            ValidationTolerancePpm = tolerancePpm,
        };

        // Act
        await workspace.PrepareAsync(SeriesTestData.Both(points: 2, rows: 3));

        // Assert
        Assert.Equal(expected, workspace.ValidationVerdict);
        Assert.Equal(expected == CounterValidationVerdict.Passes, workspace.ValidationPasses);
        Assert.Equal(expected == CounterValidationVerdict.Fails, workspace.ValidationFails);
        Assert.Equal(workspace.Comparison!.Validation.WithinTolerance, workspace.ValidationPasses);
    }

    [Fact]
    public async Task Workspace_NoSimultaneousRows_VerdictSaysSo_AndNeitherPassesNorFails()
    {
        CalibrationDocument both = SeriesTestData.Both(points: 1, rows: 2);
        both = both with { Points = [both.Points[0] with { Rows = both.Points[0].Rows.Select(row => row with { StartSkewMilliseconds = null }).ToList() }] };
        var workspace = new CalibrationWorkspace(new CalibrationCalculator(), WizardTestContext.LibraryService(), new ManualTimeProvider());

        await workspace.PrepareAsync(both);

        Assert.Equal(CounterValidationVerdict.NoSimultaneousRows, workspace.ValidationVerdict);
        Assert.False(workspace.ValidationPasses);
        Assert.False(workspace.ValidationFails);
    }

    [Fact]
    public async Task Workspace_SingleCounter_VerdictIsNotApplicable()
    {
        var workspace = new CalibrationWorkspace(new CalibrationCalculator(), WizardTestContext.LibraryService(), new ManualTimeProvider());

        await workspace.PrepareAsync(SeriesTestData.Completed());

        Assert.Equal(CounterValidationVerdict.NotApplicable, workspace.ValidationVerdict);
        Assert.False(workspace.ValidationPasses);
        Assert.False(workspace.ValidationFails);
    }

    [Fact]
    public void AcquisitionPage_ReadyFlags_FollowTheCounters_NotTheText()
    {
        // Arrange: por defecto FCA3100 armado y FPGA conectado en AUTO (los dos listos).
        using var context = new WizardTestContext();
        Assert.True(context.Page.IsFca3100Ready);
        Assert.True(context.Page.IsFpgaReady);

        // Act: el FPGA pasa a MANUAL y avisa.
        context.FpgaClient.Mode.Returns(FpgaMode.Manual);
        context.FpgaClient.StateChanged += Raise.Event();

        // Assert
        Assert.False(context.Page.IsFpgaReady);
        Assert.True(context.Page.IsFca3100Ready);
    }

    // ---------------------------------------------------------------- QA4-006: mensaje obsoleto del panel FPGA

    [Fact]
    public async Task FpgaPanel_OpenedWhileConnected_SaysConnected_NotChooseAPort()
    {
        // Arrange
        (FpgaConnectionViewModel panel, IFpgaCounterClient client) = CreateFpgaPanel(connected: true);
        client.FindPortsAsync(default).ReturnsForAnyArgs(SerialPortDiscovery.Build(["COM5"], new Dictionary<string, string?> { ["COM5"] = "FT232R" }));

        // Act
        await panel.LoadCommand.ExecuteAsync(null);
        string? afterLoad = panel.InfoMessage;
        await panel.RefreshPortsCommand.ExecuteAsync(null);

        // Assert
        Assert.Contains("Conectado en COM5", afterLoad, StringComparison.Ordinal);
        Assert.Contains("Conectado en COM5", panel.InfoMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("Elige el puerto", panel.InfoMessage, StringComparison.Ordinal);
        panel.Dispose();
    }

    [Fact]
    public async Task FpgaPanel_ConnectionLostOutsideThePanel_ReplacesTheConnectedMessage()
    {
        // Arrange
        (FpgaConnectionViewModel panel, IFpgaCounterClient client) = CreateFpgaPanel(connected: true);
        await panel.LoadCommand.ExecuteAsync(null);
        Assert.Contains("Conectado en COM5", panel.InfoMessage, StringComparison.Ordinal);

        // Act: se pierde el USB (el cliente pasa a Error y avisa).
        client.State.Returns(InstrumentConnectionState.Error);
        client.PortName.Returns((string?)null);
        client.StateChanged += Raise.Event();

        // Assert
        Assert.Null(panel.InfoMessage);

        // Y si después queda desconectado, vuelve la indicación inicial.
        client.State.Returns(InstrumentConnectionState.Disconnected);
        client.StateChanged += Raise.Event();
        Assert.Equal(FpgaConnectionViewModel.DisconnectedHint, panel.InfoMessage);
        panel.Dispose();
    }

    [Fact]
    public async Task FpgaPanel_ConnectFromThePanel_KeepsItsOwnMessage()
    {
        // Arrange
        (FpgaConnectionViewModel panel, IFpgaCounterClient client) = CreateFpgaPanel(connected: false);
        client.FindPortsAsync(default).ReturnsForAnyArgs(SerialPortDiscovery.Build(["COM5"], new Dictionary<string, string?> { ["COM5"] = "FT232R" }));
        client.ConnectAsync(default!, default!, default).ReturnsForAnyArgs(call =>
        {
            client.State.Returns(InstrumentConnectionState.Connected);
            client.PortName.Returns("COM5");
            client.StateChanged += Raise.Event();
            return new InstrumentIdentity("IBMETRO", "CONTADOR-FPGA", "1", "1.2");
        });
        await panel.LoadCommand.ExecuteAsync(null);
        await panel.RefreshPortsCommand.ExecuteAsync(null);

        // Act
        await panel.ConnectCommand.ExecuteAsync(null);

        // Assert: el aviso de la operación («Conectado a IBMETRO…») no lo pisa el cambio de estado.
        Assert.StartsWith("Conectado a IBMETRO CONTADOR-FPGA en COM5", panel.InfoMessage, StringComparison.Ordinal);
        panel.Dispose();
    }

    // ---------------------------------------------------------------- QA4-008: un solo *IDN? a un equipo mudo

    [Fact]
    public async Task FpgaConnect_DeviceNeverAnswersIdn_OneAttemptOnly_OnlyIdnIsSent_ClearMessage()
    {
        // Arrange: 3 intentos configurados; el equipo del puerto no contesta nada.
        using var rig = new FpgaTestRig(connectAttempts: 3, timeoutMilliseconds: 200);
        rig.Factory.OnOpened = transport => transport.SwallowResponses = true;

        // Act
        var ex = await Assert.ThrowsAsync<InstrumentException>(
            () => rig.Client.ConnectAsync(SimulatedFpgaTransportFactory.SimulatedPortName, FpgaCounterSettings.Default));

        // Assert
        Assert.Equal(1, rig.Factory.OpenAttempts);
        Assert.Equal(["*IDN?"], rig.Transport.Received);
        Assert.False(rig.Transport.IsOpen);
        Assert.Equal(InstrumentErrorKind.Timeout, ex.Kind);
        Assert.Contains("*IDN?", ex.Message, StringComparison.Ordinal);
        Assert.Contains("sin enviarle nada más", ex.Message, StringComparison.Ordinal);
        Assert.Equal(InstrumentConnectionState.Error, rig.Client.State);
    }

    [Fact]
    public async Task FpgaConnect_OpenFailsTransiently_IsStillRetried()
    {
        using var rig = new FpgaTestRig(autoAdvance: true, connectAttempts: 3);
        rig.Factory.CommunicationFailuresBeforeSuccess = 1;

        await rig.Client.ConnectAsync(SimulatedFpgaTransportFactory.SimulatedPortName, FpgaCounterSettings.Default);

        Assert.Equal(2, rig.Factory.OpenAttempts);
        Assert.Equal(InstrumentConnectionState.Connected, rig.Client.State);
    }

    // ---------------------------------------------------------------- Auxiliares

    private static (Fca3100ConnectionViewModel Vm, IFca3100Client Client, IFca3100SettingsStore Store) CreateFcaPanel(
        InstrumentConnectionState state = InstrumentConnectionState.Disconnected)
    {
        IFca3100Client client = Substitute.For<IFca3100Client>();
        client.State.Returns(state);
        IFca3100SettingsStore store = Substitute.For<IFca3100SettingsStore>();
        store.LoadAsync(default).ReturnsForAnyArgs(Fca3100Settings.Default);
        var vm = new Fca3100ConnectionViewModel(client, store, ImmediateDispatcher(), NullLogger<Fca3100ConnectionViewModel>.Instance);
        return (vm, client, store);
    }

    private static (FpgaConnectionViewModel Panel, IFpgaCounterClient Client) CreateFpgaPanel(bool connected)
    {
        IFpgaCounterClient client = Substitute.For<IFpgaCounterClient>();
        client.State.Returns(connected ? InstrumentConnectionState.Connected : InstrumentConnectionState.Disconnected);
        client.PortName.Returns(connected ? "COM5" : null);
        client.Mode.Returns(FpgaMode.Auto);
        client.AppliedSettings.Returns(connected ? FpgaCounterSettings.Default : null);
        IFpgaCounterSettingsStore store = Substitute.For<IFpgaCounterSettingsStore>();
        store.LoadAsync(default).ReturnsForAnyArgs(FpgaCounterSettings.Default);
        var panel = new FpgaConnectionViewModel(client, store, Substitute.For<IInstrumentSettingsAudit>(), ImmediateDispatcher(), NullLogger<FpgaConnectionViewModel>.Instance);
        return (panel, client);
    }

    private static IUiDispatcher ImmediateDispatcher()
    {
        IUiDispatcher dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        return dispatcher;
    }
}
