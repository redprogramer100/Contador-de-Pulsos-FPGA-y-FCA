using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Instruments;

public sealed class Fca3100ConnectionViewModelTests : IDisposable
{
    private readonly IFca3100Client _client = Substitute.For<IFca3100Client>();
    private readonly IFca3100SettingsStore _store = Substitute.For<IFca3100SettingsStore>();
    private readonly IUiDispatcher _dispatcher = Substitute.For<IUiDispatcher>();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "el-fca-" + Guid.NewGuid().ToString("N"));

    public Fca3100ConnectionViewModelTests()
    {
        _dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(Fca3100Settings.Default);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Defaults_MatchZeroToFiveVoltSignals()
    {
        using Fca3100ConnectionViewModel vm = CreateViewModel();

        Assert.Equal(Fca3100Settings.Default, vm.BuildSettings());
        Assert.Equal("Desconectado", vm.StateText);
        Assert.False(vm.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public async Task Load_ShowsHint_AndRestoresLastResource()
    {
        _store.LoadAsync(Arg.Any<CancellationToken>()).Returns(Fca3100Settings.Default with { LastResource = SimulatedFca3100Transport.SimulatedResource });
        using Fca3100ConnectionViewModel vm = CreateViewModel();

        await vm.LoadCommand.ExecuteAsync(null);

        Assert.Equal(SimulatedFca3100Transport.SimulatedResource, vm.ResourceName);
        Assert.Contains("Buscar", vm.InfoMessage, StringComparison.Ordinal);
        Assert.True(vm.ConnectCommand.CanExecute(null));
    }

    [Fact]
    public async Task Search_NoInstruments_ShowsClearMessage()
    {
        _client.FindInstrumentsAsync(Arg.Any<CancellationToken>()).Returns(Array.Empty<string>());
        using Fca3100ConnectionViewModel vm = CreateViewModel();

        await vm.SearchCommand.ExecuteAsync(null);

        Assert.Empty(vm.Resources);
        Assert.Contains("No se encontró ningún instrumento", vm.InfoMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Search_VisaMissing_ShowsErrorWithoutCrashing()
    {
        _client.FindInstrumentsAsync(Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<string>>(_ => throw new InstrumentException(InstrumentErrorKind.DriverMissing, "No se encontró VISA en este equipo."));
        using Fca3100ConnectionViewModel vm = CreateViewModel();

        await vm.SearchCommand.ExecuteAsync(null);

        Assert.Equal("No se encontró VISA en este equipo.", vm.ErrorMessage);
        Assert.False(vm.IsBusy);
    }

    [Fact]
    public async Task Search_SelectsFirstResource()
    {
        _client.FindInstrumentsAsync(Arg.Any<CancellationToken>()).Returns([SimulatedFca3100Transport.SimulatedResource]);
        using Fca3100ConnectionViewModel vm = CreateViewModel();

        await vm.SearchCommand.ExecuteAsync(null);

        Assert.Equal(SimulatedFca3100Transport.SimulatedResource, vm.ResourceName);
    }

    [Fact]
    public async Task ApplyAndArm_InvalidLevel_ShowsErrorAndDoesNotSend()
    {
        _client.State.Returns(InstrumentConnectionState.Connected);
        using Fca3100ConnectionViewModel vm = CreateViewModel();
        vm.ChannelA.TriggerLevelText = "7";

        await vm.ApplyAndArmCommand.ExecuteAsync(null);

        Assert.Contains("Canal A", vm.ErrorMessage, StringComparison.Ordinal);
        await _client.DidNotReceiveWithAnyArgs().ArmAsync(default!, default);
    }

    [Fact]
    public async Task ApplyAndArm_TwelveVoltRange_UsesAttenuation10_AndSaves()
    {
        _client.State.Returns(InstrumentConnectionState.Connected);
        using Fca3100ConnectionViewModel vm = CreateViewModel();
        vm.ChannelB.Range = SignalRange.ZeroToTwelveVolts;
        vm.ChannelB.TriggerLevelText = "6,0";

        await vm.ApplyAndArmCommand.ExecuteAsync(null);

        await _client.Received(1).ArmAsync(Arg.Is<Fca3100Settings>(s => s.ChannelB.Attenuation == 10 && s.ChannelB.TriggerLevelVolts == 6), Arg.Any<CancellationToken>());
        await _store.Received(1).SaveAsync(Arg.Any<Fca3100Settings>(), Arg.Any<CancellationToken>());
        Assert.Null(vm.ErrorMessage);
    }

    [Fact]
    public async Task ApplyAndArm_FiftyOhm_ShowsWarningButArms()
    {
        _client.State.Returns(InstrumentConnectionState.Connected);
        using Fca3100ConnectionViewModel vm = CreateViewModel();
        vm.ChannelA.Impedance = InputImpedance.FiftyOhm;

        await vm.ApplyAndArmCommand.ExecuteAsync(null);

        Assert.Contains("12 Vrms", vm.WarningMessage, StringComparison.Ordinal);
        await _client.Received(1).ArmAsync(Arg.Any<Fca3100Settings>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Connect_Failure_ShowsMessage()
    {
        _client.ConnectAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<InstrumentIdentity>(_ => throw new InstrumentException(InstrumentErrorKind.NotFound, "No se encontró el instrumento."));
        using Fca3100ConnectionViewModel vm = CreateViewModel();
        vm.ResourceName = "USB0::0x0699::0x3001::X::INSTR";

        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.Equal("No se encontró el instrumento.", vm.ErrorMessage);
    }

    [Fact]
    public async Task EndToEnd_WithSimulator_ConnectArmAndTestRead()
    {
        var paths = new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory }));
        var store = new Fca3100SettingsFileStore(paths, NullLogger<Fca3100SettingsFileStore>.Instance);
        using var client = new Fca3100Client(
            new SimulatedFca3100TransportFactory(TimeProvider.System),
            Options.Create(new Fca3100Options { TestGateMilliseconds = 50 }),
            TimeProvider.System,
            Substitute.For<Application.Auditing.IAuditLog>(),
            Substitute.For<Application.Session.ISessionService>(),
            NullLogger<Fca3100Client>.Instance);
        using var vm = new Fca3100ConnectionViewModel(client, store, _dispatcher, NullLogger<Fca3100ConnectionViewModel>.Instance);

        await vm.SearchCommand.ExecuteAsync(null);
        await vm.ConnectCommand.ExecuteAsync(null);
        await vm.ApplyAndArmCommand.ExecuteAsync(null);
        await vm.TestReadCommand.ExecuteAsync(null);

        Assert.True(vm.IsSimulated);
        Assert.Equal(InstrumentConnectionState.Armed, vm.State);
        Assert.Equal("FCA3100", vm.Identity?.Model);
        Assert.Contains("A:", vm.TestResultText, StringComparison.Ordinal);
        Assert.NotEmpty(vm.LogLines);
        Fca3100Settings saved = await store.LoadAsync();
        Assert.Equal(SimulatedFca3100Transport.SimulatedResource, saved.LastResource);
    }

    [Fact]
    public async Task SettingsStore_InvalidFile_FallsBackToDefaults()
    {
        var paths = new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory }));
        var store = new Fca3100SettingsFileStore(paths, NullLogger<Fca3100SettingsFileStore>.Instance);
        paths.EnsureDataDirectory();
        await File.WriteAllTextAsync(store.FilePath, "{ esto no es json");

        Assert.Equal(Fca3100Settings.Default, await store.LoadAsync());

        Fca3100Settings custom = Fca3100Settings.Default with { Mode = Fca3100Mode.Frequency, ApertureSeconds = 1 };
        await store.SaveAsync(custom);
        Assert.Equal(custom, await store.LoadAsync());
    }

    [Theory]
    [InlineData("2,5", 2.5)]
    [InlineData("2.5", 2.5)]
    [InlineData(" -1 ", -1.0)]
    public void ParseNumber_AcceptsCommaOrPoint(string text, double expected) => Assert.Equal(expected, ChannelSettingsViewModel.ParseNumber(text));

    [Fact]
    public void ParseNumber_Garbage_IsNaN() => Assert.True(double.IsNaN(ChannelSettingsViewModel.ParseNumber("abc")));

    private Fca3100ConnectionViewModel CreateViewModel() => new(_client, _store, _dispatcher, NullLogger<Fca3100ConnectionViewModel>.Instance);
}
