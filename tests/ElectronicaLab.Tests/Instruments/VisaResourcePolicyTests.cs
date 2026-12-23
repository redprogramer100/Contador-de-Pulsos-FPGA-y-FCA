using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Visa;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Instruments;

/// <summary>
/// QA4-001: lista blanca de recursos VISA (solo USB ::INSTR). COM11 es la CNC del laboratorio y no debe llegar nunca a
/// <c>viOpen</c>, ni por su nombre VISA (<c>ASRL11::INSTR</c>) ni por el alias <c>COM11</c>. Ninguna prueba abre un recurso
/// real: el cliente usa una fábrica falsa y, con la fábrica VISA real, solo se prueban nombres rechazados e inofensivos.
/// </summary>
public sealed class VisaResourcePolicyTests : IDisposable
{
    private const string TektronixUsb = "USB0::0x0699::0x3001::C012345::INSTR";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "el-visa-policy-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(TektronixUsb)]
    [InlineData("usb0::0x0699::0x3001::c012345::instr")]
    [InlineData("USB::0x0699::0x3001::C012345::INSTR")]
    [InlineData("USB1::0x0699::0x3001::C012345::0::INSTR")]
    [InlineData("USB0::0x0957::0x1755::MY1::INSTR")]
    public void IsAllowed_UsbInstrument_ReturnsTrue(string resource)
    {
        Assert.True(VisaResourcePolicy.IsAllowed(resource));
    }

    [Theory]
    [InlineData("ASRL11::INSTR")]
    [InlineData("asrl11::instr")]
    [InlineData("ASRL11")]
    [InlineData("COM11")]
    [InlineData("com11")]
    [InlineData("ASRL3::INSTR")]
    [InlineData(" " + TektronixUsb)]
    [InlineData(TektronixUsb + " ")]
    [InlineData(TektronixUsb + "\n")]
    [InlineData("USB0::0x0699::0x3001::C01 2345::INSTR")]
    [InlineData("TCPIP0::192.168.0.10::INSTR")]
    [InlineData("TCPIP0::192.168.0.10::5025::SOCKET")]
    [InlineData("GPIB0::10::INSTR")]
    [InlineData("USB0::0x0699::0x3001::C012345::RAW")]
    [InlineData("USB0::0x699::0x3001::C012345::INSTR")]
    [InlineData("FCA3100")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsAllowed_AnythingButUsbInstr_ReturnsFalse(string? resource)
    {
        Assert.False(VisaResourcePolicy.IsAllowed(resource));
    }

    [Fact]
    public void ThrowIfNotAllowed_SerialResource_ThrowsInvalidStateWithAClearMessage()
    {
        var ex = Assert.Throws<InstrumentException>(() => VisaResourcePolicy.ThrowIfNotAllowed("ASRL11::INSTR"));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Contains("COM11", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(" " + TektronixUsb)]
    [InlineData("TCPIP0::192.168.0.10::INSTR")]
    [InlineData("GPIB0::10::INSTR")]
    public async Task Fca3100Connect_NotAUsbInstrument_NeverReachesTheFactory_AndKeepsTheState(string resource)
    {
        // Arrange
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        using Fca3100Client client = CreateClient(factory);

        // Act
        var ex = await Assert.ThrowsAsync<InstrumentException>(() => client.ConnectAsync(resource));

        // Assert
        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        factory.DidNotReceiveWithAnyArgs().Open(default!, default);
        Assert.Equal(InstrumentConnectionState.Disconnected, client.State);
    }

    [Fact]
    public async Task Fca3100Connect_UsbInstrument_ReachesTheFactory()
    {
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        factory.Open(Arg.Any<string>(), Arg.Any<TimeSpan>()).Returns(_ => throw new InstrumentException(InstrumentErrorKind.NotFound, "no"));
        using Fca3100Client client = CreateClient(factory);

        await Assert.ThrowsAsync<InstrumentException>(() => client.ConnectAsync(TektronixUsb));

        factory.Received(1).Open(TektronixUsb, Arg.Any<TimeSpan>());
    }

    [Fact]
    public async Task Fca3100FindInstruments_FactoryReturnsSerialResources_OnlyUsbAreOffered()
    {
        // Arrange: una implementación VISA podría devolver ASRL aunque la expresión pida USB.
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        factory.FindResources(Arg.Any<string>()).Returns(["ASRL11::INSTR", "ASRL1::INSTR", TektronixUsb]);
        using Fca3100Client client = CreateClient(factory);

        // Act
        IReadOnlyList<string> found = await client.FindInstrumentsAsync();

        // Assert
        Assert.Equal([TektronixUsb], found);
    }

    [Theory]
    [InlineData(" " + TektronixUsb)]
    [InlineData("GPIB0::99::INSTR")]
    public void VisaFactoryOpen_NotAUsbInstrument_ThrowsBeforeTouchingVisa(string resource)
    {
        // Solo nombres inofensivos: si la barrera fallara, la prueba no debe poder abrir un puerto serie real.
        using var factory = new VisaScpiTransportFactory();

        var ex = Assert.Throws<InstrumentException>(() => factory.Open(resource, TimeSpan.FromSeconds(1)));

        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(VisaResourcePolicy.Message, ex.Message);
    }

    [Theory]
    [InlineData("ASRL11::INSTR")]
    [InlineData("COM11")]
    public void SettingsValidator_ForbiddenLastResource_IsAnError(string resource)
    {
        Fca3100ValidationResult result = Fca3100SettingsValidator.Validate(Fca3100Settings.Default with { LastResource = resource });

        Assert.False(result.IsValid);
        Assert.Contains(VisaResourcePolicy.Message, result.Errors);
    }

    [Fact]
    public void SettingsValidator_UsbLastResource_IsValid()
    {
        Assert.True(Fca3100SettingsValidator.Validate(Fca3100Settings.Default with { LastResource = TektronixUsb }).IsValid);
    }

    [Theory]
    [InlineData("ASRL11::INSTR")]
    [InlineData("COM11")]
    public async Task SettingsStoreLoad_ForbiddenLastResource_IsDiscarded_AndTheRestIsKept(string resource)
    {
        // Arrange: fca3100.json con la CNC como último recurso y una apertura distinta de la de fábrica.
        var store = new Fca3100SettingsFileStore(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<Fca3100SettingsFileStore>.Instance);
        Fca3100Settings saved = Fca3100Settings.Default with { ApertureSeconds = 2.5 };
        await store.SaveAsync(saved);
        string json = await File.ReadAllTextAsync(store.FilePath);
        await File.WriteAllTextAsync(store.FilePath, json.Replace("\"LastResource\": null", $"\"LastResource\": \"{resource}\"", StringComparison.Ordinal));
        Assert.Contains(resource, await File.ReadAllTextAsync(store.FilePath), StringComparison.Ordinal);

        // Act
        Fca3100Settings loaded = await store.LoadAsync();

        // Assert
        Assert.Null(loaded.LastResource);
        Assert.Equal(2.5, loaded.ApertureSeconds);
    }

    private static Fca3100Client CreateClient(IScpiTransportFactory factory) => new(
        factory,
        Options.Create(new Fca3100Options { ConnectAttempts = 1 }),
        TimeProvider.System,
        Substitute.For<IAuditLog>(),
        Substitute.For<ISessionService>(),
        NullLogger<Fca3100Client>.Instance);
}
