using System.Globalization;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Session;
using ElectronicaLab.Desktop.Converters;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;
using ElectronicaLab.Infrastructure.Instruments.Visa;
using ElectronicaLab.Infrastructure.Options;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Qa.Iteration5;

/// <summary>
/// QA iteración 5: intento adversarial de romper QA4-001 (COM11 = CNC por VISA/FCA3100) y regresiones de la ronda QA4.
/// Nunca se abre un recurso real: el cliente usa una fábrica falsa; con la fábrica VISA real solo se pasan nombres que la
/// lista blanca rechaza y que, aunque llegaran a viOpen, no podrían abrir un puerto serie (GPIB/VXI/USB RAW inexistentes).
/// </summary>
public sealed class Qa5VisaAdversarialTests : IDisposable
{
    private const string Usb = "USB0::0x0699::0x3001::C012345::INSTR";

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "electronicalab-qa5", Guid.NewGuid().ToString("N"));

    public Qa5VisaAdversarialTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    /// <summary>Variantes de COM11/serie, espacios, saltos, encadenados y USB no INSTR: todas deben rechazarse.</summary>
    public static TheoryData<string> DangerousOrMalformed() => new()
    {
        "ASRL11::INSTR\n",
        "\tASRL11::INSTR",
        "ASRL11::INSTR\r\n",
        "ASRL11::INSTR\0",
        "ASRL::11::INSTR",
        "ASRL/dev/ttyS10::INSTR",
        "ASRL11::SOCKET",
        "COM11::INSTR",
        "com11",
        "COM11:",
        @"\\.\COM11",
        "ＡＳＲＬ11::INSTR",
        "ASRL11::INSTR" + Usb,
        Usb + "\r\n",
        Usb + "\t",
        Usb + "\u00A0",
        "\u00A0" + Usb,
        Usb + "\u2028",
        Usb + "\u0085",
        Usb + "\nASRL11::INSTR",
        Usb + "::ASRL11::INSTR",
        Usb + ";ASRL11::INSTR",
        "ASRL11::INSTR;" + Usb,
        "USB0::0x0699::0x3001::C012345::RAW",
        "usb0::0x0699::0x3001::c012345::raw",
        "USB0::0x0699::0x3001::C012345::0::RAW",
        "USB0::0x0699::0x3001::::INSTR",
        "USB0::0x0699::0x3001::C012345::-1::INSTR",
        "USB0::0x00699::0x3001::C012345::INSTR",
        "USB0::0x0699::0x3001::C012345::INSTR::INSTR",
        "USB0::0x0699::0x3001::C01\t2345::INSTR",
        "USB0::0x0699::0x3001::C01\n2345::INSTR",
        "USB0::0x0699::0x3001::C012345::INSTR\0ASRL11::INSTR",
        "VXI0::1::INSTR",
        "PXI0::1::INSTR",
        "TCPIP::localhost::INSTR",
        "USB-COM11",
        "CNC",
    };

    /// <summary>
    /// Nombres que parecen USB pero llevan caracteres no ASCII o de control dentro del número de serie o del número de
    /// interfaz. No abren un puerto serie (el prefijo sigue siendo USB), pero el canónico de VISA es ASCII: si no se puede
    /// analizar como USB, NI-VISA lo busca como alias. QA5-001 (defensa en profundidad): deberían rechazarse.
    /// </summary>
    public static TheoryData<string> NonAsciiLookalikes() => new()
    {
        "USB\u0660::0x0699::0x3001::C012345::INSTR",        // dígito arábigo-índico como número de interfaz
        "USB\uFF10::0x0699::0x3001::C012345::INSTR",        // dígito de ancho completo
        "USB0::0x0699::0x3001::C012345::\u0661::INSTR",     // número de interfaz USB no ASCII
        "USB0::0x0699::0x3001::C012345\u200B::INSTR",       // espacio de ancho cero en la serie
        "USB0::0x0699::0x3001::C012345\0::INSTR",           // NUL: viOpen recibe «USB0::0x0699::0x3001::C012345»
        "USB0::0x0699::0x3001::C012345\u001B::INSTR",       // carácter de control
        "U\u017FB0::0x0699::0x3001::C012345::INSTR",        // «ſ» (s larga): IgnoreCase la iguala a «s»
        "USB0::0x0699::0x3001::C012345::IN\u017FTR",        // «ſ» en INSTR
    };

    // ---------------------------------------------------------------- Política

    [Theory]
    [MemberData(nameof(DangerousOrMalformed))]
    public void IsAllowed_DangerousOrMalformedResource_ReturnsFalse(string resource)
    {
        // Act
        bool allowed = VisaResourcePolicy.IsAllowed(resource);

        // Assert
        Assert.False(allowed, $"Se aceptó «{Escape(resource)}».");
    }

    [Theory]
    [MemberData(nameof(NonAsciiLookalikes))]
    public void IsAllowed_NonAsciiOrControlCharacters_ReturnsFalse(string resource)
    {
        // Act
        bool allowed = VisaResourcePolicy.IsAllowed(resource);

        // Assert: QA5-001. Falla hoy: \d de .NET acepta dígitos Unicode y [^:\s] acepta NUL, controles y ZWSP.
        Assert.False(allowed, $"QA5-001: se aceptó «{Escape(resource)}», que no es un canónico VISA ASCII.");
    }

    [Theory]
    [InlineData("ASRL11::INSTR")]
    [InlineData("COM11")]
    public void IsAllowed_UnderTurkishCulture_StillRejectsTheCnc(string resource)
    {
        // Arrange: la «i» turca no debe cambiar nada (la expresión es CultureInvariant).
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
        try
        {
            // Act + Assert
            Assert.False(VisaResourcePolicy.IsAllowed(resource));
            Assert.True(VisaResourcePolicy.IsAllowed(Usb.ToLowerInvariant()));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void IsAllowed_VeryLongSerial_AnswersQuickly_WithoutRegexTimeout()
    {
        // Arrange: 1 MB sin «::» al final (peor caso de retroceso).
        string resource = "USB0::0x0699::0x3001::" + new string('A', 1_000_000) + "::INST";

        // Act
        bool allowed = VisaResourcePolicy.IsAllowed(resource);

        // Assert
        Assert.False(allowed);
    }

    // ---------------------------------------------------------------- Cliente del FCA3100 (fábrica falsa)

    [Theory]
    [MemberData(nameof(DangerousOrMalformed))]
    public async Task Fca3100Connect_DangerousResource_NeverReachesTheFactory(string resource)
    {
        // Arrange
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        using Fca3100Client client = CreateClient(factory);

        // Act
        Exception? ex = await Record.ExceptionAsync(() => client.ConnectAsync(resource));

        // Assert: rechazo (ArgumentException para vacíos/espacios, InstrumentException para el resto), sin tocar VISA.
        Assert.NotNull(ex);
        Assert.True(ex is InstrumentException or ArgumentException, ex.GetType().Name);
        factory.DidNotReceiveWithAnyArgs().Open(default!, default);
        Assert.Equal(InstrumentConnectionState.Disconnected, client.State);
    }

    [Fact]
    public async Task Fca3100Find_FactoryReturnsDangerousResources_OnlyCanonicalUsbInstrIsOffered()
    {
        // Arrange: una VISA rara podría devolver serie, RAW, con saltos o encadenados aunque se pida USB?*INSTR.
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        factory.FindResources(Arg.Any<string>()).Returns(
            ["ASRL11::INSTR", "COM11", Usb + "\n", "USB0::0x0699::0x3001::C012345::RAW", Usb + "::ASRL11::INSTR", Usb, Usb.ToLowerInvariant()]);
        using Fca3100Client client = CreateClient(factory);

        // Act
        IReadOnlyList<string> found = await client.FindInstrumentsAsync();

        // Assert: el duplicado en minúsculas se elimina.
        Assert.Equal([Usb], found);
    }

    [Fact]
    public async Task Fca3100Panel_ConnectExecutedDirectlyWithTheCnc_RealClientStopsItBeforeTheFactory()
    {
        // Arrange: aunque la vista no lo permita, se fuerza el recurso y se ejecuta el comando sin mirar CanExecute.
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        using Fca3100Client client = CreateClient(factory);
        IFca3100SettingsStore store = Substitute.For<IFca3100SettingsStore>();
        store.LoadAsync(default).ReturnsForAnyArgs(Fca3100Settings.Default);
        using var vm = new Fca3100ConnectionViewModel(client, store, ImmediateDispatcher(), NullLogger<Fca3100ConnectionViewModel>.Instance);
        vm.ResourceName = "ASRL11::INSTR";

        // Act
        bool canConnect = vm.ConnectCommand.CanExecute(null);
        await vm.ConnectCommand.ExecuteAsync(null);

        // Assert
        Assert.False(canConnect);
        factory.DidNotReceiveWithAnyArgs().Open(default!, default);
        Assert.NotEqual(InstrumentConnectionState.Connected, client.State);
    }

    [Fact]
    public async Task Fca3100Panel_SearchReturnsTheCnc_ItIsNeverListed()
    {
        // Arrange
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        factory.FindResources(Arg.Any<string>()).Returns(["ASRL11::INSTR", "COM11"]);
        using Fca3100Client client = CreateClient(factory);
        IFca3100SettingsStore store = Substitute.For<IFca3100SettingsStore>();
        store.LoadAsync(default).ReturnsForAnyArgs(Fca3100Settings.Default);
        using var vm = new Fca3100ConnectionViewModel(client, store, ImmediateDispatcher(), NullLogger<Fca3100ConnectionViewModel>.Instance);

        // Act
        await vm.SearchCommand.ExecuteAsync(null);

        // Assert
        Assert.Empty(vm.Resources);
        Assert.False(vm.ConnectCommand.CanExecute(null));
    }

    // ---------------------------------------------------------------- Fábrica VISA real (solo nombres inofensivos)

    [Theory]
    [InlineData("GPIB7::99::INSTR")]
    [InlineData("VXI9::99::INSTR")]
    [InlineData("USB0::0x0699::0x3001::QA5NOEXISTE::RAW")]
    [InlineData("USB0::0x0699::0x3001::QA5NOEXISTE::INSTR\r\n")]
    [InlineData("USB0::0x0699::0x3001::QA5NOEXISTE::INSTR\0")]
    public void VisaFactoryOpen_RejectedHarmlessName_ThrowsBeforeViOpen(string resource)
    {
        // Arrange
        using var factory = new VisaScpiTransportFactory();

        // Act
        var ex = Assert.Throws<InstrumentException>(() => factory.Open(resource, TimeSpan.FromMilliseconds(100)));

        // Assert: el mensaje es el de la lista blanca, no un error de VISA (no se llegó a cargar visa32.dll).
        Assert.Equal(InstrumentErrorKind.InvalidState, ex.Kind);
        Assert.Equal(VisaResourcePolicy.Message, ex.Message);
    }

    // ---------------------------------------------------------------- fca3100.json manipulado

    [Theory]
    [InlineData("\"ASRL11::INSTR\\n\"")]
    [InlineData("\"\\u0041SRL11::INSTR\"")]
    [InlineData("\"\\u0009ASRL11::INSTR\"")]
    [InlineData("\" COM11 \"")]
    [InlineData("\"USB0::0x0699::0x3001::C012345::INSTR\\u0000\"")]
    [InlineData("\"USB0::0x0699::0x3001::C012345::INSTR::ASRL11::INSTR\"")]
    public async Task SettingsStoreLoad_TamperedLastResource_IsDiscarded_AndTheRestIsKept(string jsonValue)
    {
        // Arrange
        Fca3100SettingsFileStore store = CreateStore();
        await store.SaveAsync(Fca3100Settings.Default with { ApertureSeconds = 3.5 });
        string json = await File.ReadAllTextAsync(store.FilePath);
        Assert.Contains("\"LastResource\": null", json, StringComparison.Ordinal);
        await File.WriteAllTextAsync(store.FilePath, json.Replace("\"LastResource\": null", "\"LastResource\": " + jsonValue, StringComparison.Ordinal));

        // Act
        Fca3100Settings loaded = await store.LoadAsync();

        // Assert
        Assert.Null(loaded.LastResource);
        Assert.Equal(3.5, loaded.ApertureSeconds);
    }

    [Fact]
    public async Task SettingsStoreLoad_DuplicatedLastResource_UsbThenCnc_TheCncIsDiscarded()
    {
        // Arrange: JSON con la clave repetida (System.Text.Json se queda con la última).
        Fca3100SettingsFileStore store = CreateStore();
        await store.SaveAsync(Fca3100Settings.Default);
        string json = await File.ReadAllTextAsync(store.FilePath);
        await File.WriteAllTextAsync(
            store.FilePath,
            json.Replace("\"LastResource\": null", $"\"LastResource\": \"{Usb}\", \"LastResource\": \"ASRL11::INSTR\"", StringComparison.Ordinal));

        // Act
        Fca3100Settings loaded = await store.LoadAsync();

        // Assert
        Assert.NotEqual("ASRL11::INSTR", loaded.LastResource);
        Assert.True(loaded.LastResource is null || VisaResourcePolicy.IsAllowed(loaded.LastResource));
    }

    [Fact]
    public async Task SettingsStoreLoad_LastResourceOfTheWrongType_FallsBackToDefaults_WithoutThrowing()
    {
        // Arrange
        Fca3100SettingsFileStore store = CreateStore();
        await store.SaveAsync(Fca3100Settings.Default with { ApertureSeconds = 3.5 });
        string json = await File.ReadAllTextAsync(store.FilePath);
        await File.WriteAllTextAsync(store.FilePath, json.Replace("\"LastResource\": null", "\"LastResource\": [\"ASRL11::INSTR\"]", StringComparison.Ordinal));

        // Act
        Fca3100Settings loaded = await store.LoadAsync();

        // Assert
        Assert.Null(loaded.LastResource);
    }

    [Fact]
    public async Task Fca3100Panel_TamperedJsonWithTheCnc_IsNotPreloaded_NorConnectable()
    {
        // Arrange: almacén real con fca3100.json manipulado y cliente real con fábrica falsa.
        Fca3100SettingsFileStore store = CreateStore();
        await store.SaveAsync(Fca3100Settings.Default);
        string json = await File.ReadAllTextAsync(store.FilePath);
        await File.WriteAllTextAsync(store.FilePath, json.Replace("\"LastResource\": null", "\"LastResource\": \"asrl11::instr\"", StringComparison.Ordinal));
        IScpiTransportFactory factory = Substitute.For<IScpiTransportFactory>();
        using Fca3100Client client = CreateClient(factory);
        using var vm = new Fca3100ConnectionViewModel(client, store, ImmediateDispatcher(), NullLogger<Fca3100ConnectionViewModel>.Instance);

        // Act
        await vm.LoadCommand.ExecuteAsync(null);

        // Assert
        Assert.DoesNotContain("asrl", vm.ResourceName, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(vm.Resources);
        Assert.False(vm.ConnectCommand.CanExecute(null));
        factory.DidNotReceiveWithAnyArgs().Open(default!, default);
    }

    // ---------------------------------------------------------------- Arquitectura: una sola puerta a VISA

    [Fact]
    public void Source_OnlyTheVisaFactoryAndTheSimulatorImplementTheScpiFactory_AndOnlyTheFca3100ClientOpensIt()
    {
        // Arrange
        string src = Path.Combine(FindRepositoryRoot(), "src");
        string[] files = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        // Act
        string[] implementers = files.Where(path => File.ReadAllText(path).Contains(": IScpiTransportFactory", StringComparison.Ordinal))
            .Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()!;
        string[] openers = files.Where(path => File.ReadAllText(path).Contains("_factory.Open(", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToArray()!;
        string[] visaImports = files.Where(path => File.ReadAllText(path).Contains("EntryPoint = \"viOpen\"", StringComparison.Ordinal))
            .Select(Path.GetFileName).ToArray()!;

        // Assert
        Assert.Equal(["SimulatedFca3100Transport.cs", "VisaScpiTransport.cs"], implementers);
        Assert.Contains("Fca3100Client.cs", openers);
        Assert.Equal(["VisaNative.cs"], visaImports);
    }

    // ---------------------------------------------------------------- QA4-007: «−0,0 ms»

    [Theory]
    [InlineData("−0,0 ms", "0,0 ms")]
    [InlineData("-0,000", "0,000")]
    [InlineData("-0", "0")]
    [InlineData("-0,05 ms", "-0,05 ms")]
    [InlineData("−0,1 ms", "−0,1 ms")]
    [InlineData("-10,0 ms", "-10,0 ms")]
    [InlineData("-0,0 ms / -3,4 ms", "0,0 ms / -3,4 ms")]
    [InlineData("P1-0", "P1-0")]
    public void NegativeZeroFree_Normalize_OnlyRemovesTheSignOfARoundedZero(string input, string expected)
    {
        Assert.Equal(expected, NegativeZeroFreeConverter.Normalize(input));
    }

    [Theory]
    [InlineData(-0.04, "0,0 ms")]
    [InlineData(-0.06, "-0,1 ms")]
    [InlineData(double.NaN, "")]
    [InlineData(double.NegativeInfinity, "")]
    public void NegativeZeroFree_ConvertNumber_SpanishCulture(double value, string expected)
    {
        // Arrange
        var converter = new NegativeZeroFreeConverter();

        // Act
        object text = converter.Convert(value, typeof(string), "0.0| ms", new CultureInfo("es-ES"));

        // Assert
        Assert.Equal(expected, text);
    }

    // ---------------------------------------------------------------- Auxiliares

    private Fca3100SettingsFileStore CreateStore() =>
        new(new StoragePaths(Options.Create(new StorageOptions { DataDirectory = _directory })), NullLogger<Fca3100SettingsFileStore>.Instance);

    private static Fca3100Client CreateClient(IScpiTransportFactory factory) => new(
        factory,
        Options.Create(new Fca3100Options { ConnectAttempts = 1 }),
        TimeProvider.System,
        Substitute.For<IAuditLog>(),
        Substitute.For<ISessionService>(),
        NullLogger<Fca3100Client>.Instance);

    private static IUiDispatcher ImmediateDispatcher()
    {
        IUiDispatcher dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        return dispatcher;
    }

    private static string Escape(string text) =>
        string.Concat(text.Select(c => c < 0x20 || c > 0x7E ? $"\\u{(int)c:X4}" : c.ToString()));

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "ElectronicaLab.sln")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("No se encontró ElectronicaLab.sln.");
    }
}
