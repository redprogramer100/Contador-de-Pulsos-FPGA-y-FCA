using System.Reflection;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Serial;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>
/// COM11 es la CNC del laboratorio: ninguna capa debe abrirlo (plan §11). Estas pruebas NO abren puertos reales: la
/// fábrica real se construye con un «abridor» falso que registra si se le llamó.
/// </summary>
public sealed class ForbiddenSerialPortsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLab-fpga", "forbidden-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("COM11")]
    [InlineData("com11")]
    [InlineData(" COM11 ")]
    [InlineData(@"\\.\COM11")]
    [InlineData("COM011")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsForbidden_Com11VariantsAndEmpty_True(string? name)
    {
        Assert.True(ForbiddenSerialPorts.IsForbidden(name));
    }

    [Theory]
    [InlineData("COM1")]
    [InlineData("COM5")]
    [InlineData("COM110")]
    [InlineData("COM111")]
    public void IsForbidden_OtherPorts_False(string name)
    {
        Assert.False(ForbiddenSerialPorts.IsForbidden(name));
    }

    [Fact]
    public void ForbiddenList_IsFixedInCode_AndCannotBeChangedAtRuntime()
    {
        Assert.Contains(11, ForbiddenSerialPorts.PortNumbers);
        Assert.False(ForbiddenSerialPorts.PortNumbers is ICollection<int> { IsReadOnly: false });
        PropertyInfo property = typeof(ForbiddenSerialPorts).GetProperty(nameof(ForbiddenSerialPorts.PortNumbers))!;
        Assert.Null(property.SetMethod);
        Assert.DoesNotContain(typeof(ForbiddenSerialPorts).GetFields(BindingFlags.Public | BindingFlags.Static), field => !field.IsLiteral && !field.IsInitOnly);
    }

    [Theory]
    [InlineData("COM11")]
    [InlineData("com11")]
    [InlineData(" COM11 ")]
    [InlineData(@"\\.\COM11")]
    [InlineData("COM011")]
    public void RealFactory_Com11_RejectedWithoutTouchingSerialPort(string name)
    {
        var opened = new List<string>();
        var factory = new SerialPortLineTransportFactory(port => { opened.Add(port); throw new InvalidOperationException("no debe llamarse"); }, () => []);

        var ex = Assert.Throws<InstrumentException>(() => factory.Open(name));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(ForbiddenSerialPorts.Message, ex.Message);
        Assert.Empty(opened);
    }

    [Theory]
    [InlineData(@"\\.\COM5")]
    [InlineData("LPT1")]
    [InlineData("COM0")]
    [InlineData(@"C:\Windows\x")]
    public void RealFactory_NonComNames_RejectedWithoutTouchingSerialPort(string name)
    {
        var opened = new List<string>();
        var factory = new SerialPortLineTransportFactory(port => { opened.Add(port); throw new InvalidOperationException(); }, () => []);

        var ex = Assert.Throws<InstrumentException>(() => factory.Open(name));

        Assert.Equal(InstrumentErrorKind.NotFound, ex.Kind);
        Assert.Empty(opened);
    }

    [Fact]
    public void RealFactory_AllowedPort_IsNormalizedAndPassedToOpener()
    {
        var opened = new List<string>();
        ISerialLineTransport fake = Substitute.For<ISerialLineTransport>();
        var factory = new SerialPortLineTransportFactory(port => { opened.Add(port); return fake; }, () => []);

        ISerialLineTransport transport = factory.Open(" com5 ");

        Assert.Same(fake, transport);
        Assert.Equal(["COM5"], opened);
    }

    [Fact]
    public void RealFactory_FindPorts_NeverReturnsCom11()
    {
        var factory = new SerialPortLineTransportFactory(
            _ => throw new InvalidOperationException(),
            () => [new SerialPortCandidate("COM11", "CNC", true), new SerialPortCandidate("COM5", null, true)]);

        Assert.Equal(["COM5"], factory.FindPorts().Select(port => port.PortName));
    }

    [Fact]
    public void Discovery_FiltersCom11_MarksFt232_AndListsThemFirst()
    {
        IReadOnlyList<SerialPortCandidate> ports = SerialPortDiscovery.Build(
            ["COM11", "COM3", "COM5", "com5", " COM1 ", "COM011"],
            new Dictionary<string, string?> { ["COM5"] = "USB Serial Port (COM5)", ["COM11"] = "CNC FTDI", ["COM9"] = null });

        Assert.Equal(["COM5", "COM1", "COM3"], ports.Select(port => port.PortName));
        Assert.True(ports[0].IsFtdiCounterCandidate);
        Assert.Equal("USB Serial Port (COM5)", ports[0].Description);
        Assert.False(ports[1].IsFtdiCounterCandidate);
    }

    [Fact]
    public void SimulatedFactory_Com11_RejectedAndNotListed()
    {
        var factory = new SimulatedFpgaTransportFactory(TimeProvider.System);

        var ex = Assert.Throws<InstrumentException>(() => factory.Open("COM11"));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(0, factory.OpenAttempts);
        Assert.DoesNotContain(factory.FindPorts(), port => ForbiddenSerialPorts.IsForbidden(port.PortName));
    }

    [Theory]
    [InlineData("COM11")]
    [InlineData(@"\\.\COM11")]
    [InlineData(" com11")]
    public async Task Client_ConnectToCom11_RefusedBeforeCallingTheFactory(string name)
    {
        ISerialLineTransportFactory factory = Substitute.For<ISerialLineTransportFactory>();
        using FpgaCounterClient client = CreateClient(factory);

        var ex = await Assert.ThrowsAsync<InstrumentException>(() => client.ConnectAsync(name, FpgaCounterSettings.Default));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(ForbiddenSerialPorts.Message, ex.Message);
        factory.DidNotReceiveWithAnyArgs().Open(default!);
        Assert.Equal(InstrumentConnectionState.Disconnected, client.State);
    }

    [Fact]
    public async Task Client_FindPorts_FiltersCom11EvenIfTheFactoryReturnsIt()
    {
        ISerialLineTransportFactory factory = Substitute.For<ISerialLineTransportFactory>();
        factory.FindPorts().Returns([new SerialPortCandidate("COM11", null, false), new SerialPortCandidate("COM3", null, false), new SerialPortCandidate("COM5", "FT232R", true)]);
        using FpgaCounterClient client = CreateClient(factory);

        IReadOnlyList<SerialPortCandidate> ports = await client.FindPortsAsync();

        Assert.Equal(["COM5", "COM3"], ports.Select(port => port.PortName));
    }

    [Fact]
    public void OptionsClasses_HaveNoSettingThatCouldAllowAPort()
    {
        // Ninguna opción de configuración (appsettings) puede decir qué puertos se permiten o se prohíben.
        Assembly[] assemblies = [typeof(FpgaOptions).Assembly, typeof(FpgaCounterSettings).Assembly];
        string[] suspicious = ["Forbidden", "Blocked", "Allow", "Blacklist", "Whitelist", "PortName", "SerialPort"];
        var hits = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsPublic && type.Name.EndsWith("Options", StringComparison.Ordinal))
            .SelectMany(type => type.GetProperties().Select(property => $"{type.Name}.{property.Name}"))
            .Where(name => suspicious.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.Empty(hits);
    }

    [Fact]
    public async Task SettingsStore_DiscardsForbiddenLastPort_AndRefusesToSaveIt()
    {
        var store = new FpgaCounterSettingsFileStore(
            new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })),
            NullLogger<FpgaCounterSettingsFileStore>.Instance);
        await store.SaveAsync(FpgaCounterSettings.Default with { LastPortName = "COM5", TimeBaseCorrectionPpm = -16 });
        string json = await File.ReadAllTextAsync(store.FilePath);
        await File.WriteAllTextAsync(store.FilePath, json.Replace("\"COM5\"", "\"COM11\"", StringComparison.Ordinal));

        FpgaCounterSettings loaded = await store.LoadAsync();

        Assert.Null(loaded.LastPortName);
        Assert.Equal(-16, loaded.TimeBaseCorrectionPpm);
        await Assert.ThrowsAsync<ArgumentException>(() => store.SaveAsync(FpgaCounterSettings.Default with { LastPortName = "COM11" }));
    }

    private static FpgaCounterClient CreateClient(ISerialLineTransportFactory factory) => new(
        factory,
        Options.Create(new FpgaOptions { TimeoutMilliseconds = 500, ConnectAttempts = 1 }),
        TimeProvider.System,
        Substitute.For<IAuditLog>(),
        Substitute.For<ISessionService>(),
        NullLogger<FpgaCounterClient>.Instance);
}
