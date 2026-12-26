using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using ElectronicaLab.Application.Auditing;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels;
using ElectronicaLab.Infrastructure.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Series;
using ElectronicaLab.Tests.Instruments.Fpga;
using ElectronicaLab.Tests.Series;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;

namespace ElectronicaLab.Tests.Qa.Iteration6;

/// <summary>
/// QA6: conformidad con la guía del firmware v1.3 (§3.4, §3.5, §6), simulador tras *RST, COM11 en las rutas nuevas,
/// trazabilidad del filtro en Excel/CSV/borrador y cierre del panel durante «Probar filtro».
/// </summary>
public sealed class Qa6FirmwareAndTraceTests : IDisposable
{
    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ElectronicaLabQa6", Guid.NewGuid().ToString("N"));

    public Qa6FirmwareAndTraceTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-ES");
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        CultureInfo.CurrentCulture = _previousCulture;
        Directory.Delete(_directory, recursive: true);
    }

    // ---------------- Guía §3.5: conversiones ----------------

    [Theory]
    [InlineData(0, 50e6)]
    [InlineData(10, 5e6)]
    [InlineData(20, 2.5e6)]
    [InlineData(100, 500e3)]
    [InlineData(255, 1.0 / (2 * 255 * 10e-9))]
    public void MaxFrequencyHz_MatchesGuideTable(int cycles, double expectedHz)
    {
        Assert.Equal(expectedHz, FpgaNoiseFilter.MaxFrequencyHz(cycles), 6);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("4", 0)]
    [InlineData("200", 20)]
    [InlineData("204,9", 20)]
    [InlineData("206", 21)]
    [InlineData("2549", 255)]
    [InlineData("2550", 255)]
    [InlineData("2550 ns", 255)]
    [InlineData(" 200NS ", 20)]
    public void TryParseNanoseconds_ValidRange_RoundsToNearestCycle(string text, int expected)
    {
        Assert.True(FpgaNoiseFilter.TryParseNanoseconds(text, out int cycles, out string? error), error);
        Assert.Equal(expected, cycles);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("2550,1")]
    [InlineData("2551")]
    [InlineData("NaN")]
    [InlineData("∞")]
    [InlineData("")]
    [InlineData("doscientos")]
    public void TryParseNanoseconds_OutOfRangeOrGarbage_IsRejected(string text)
    {
        Assert.False(FpgaNoiseFilter.TryParseNanoseconds(text, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData("2.550")]
    [InlineData("1.000")]
    public void TryParseNanoseconds_ThousandsSeparatorAsShownInTheErrorMessage_DoesNotSilentlyTurnTheFilterOff(string text)
    {
        // QA6-003: el propio mensaje de error dice «entre 0 y 2.550 ns» (es-ES). Si el usuario escribe «1.000» queriendo
        // 1 µs, hoy se lee 1 ns → 0 ciclos → filtro APAGADO (con un aviso pequeño «se usará 0 ns»).
        // Se admite leerlo como miles (1000 ns) o rechazarlo con un error; lo que no vale es aceptarlo como «0 ns».
        bool ok = FpgaNoiseFilter.TryParseNanoseconds(text, out int cycles, out _);
        Assert.False(ok && cycles == 0, $"«{text}» se aceptó como {cycles} ciclos (filtro apagado).");
    }

    // ---------------- Guía §6: CH? ----------------

    [Theory]
    [InlineData("CH1 SRC=1 EDGE=R FILT=20", 1, 1, FpgaEdge.Rising, 20)]
    [InlineData("CH2 SRC=3 EDGE=R FILT=0", 2, 3, FpgaEdge.Rising, 0)]
    [InlineData("CH4 SRC=11 EDGE=O FILT=255", 4, 11, FpgaEdge.Off, 255)]
    public void ParseChannel_GuideLiterals(string line, int channel, int source, FpgaEdge edge, int filter)
    {
        Assert.Equal((channel, source, edge, filter), FpgaProtocol.ParseChannel(line));
    }

    [Theory]
    [InlineData("CH1 SRC=1 EDGE=R")]
    [InlineData("CH1 SRC=1 EDGE=X FILT=20")]
    [InlineData("ERR 2")]
    public void ParseChannel_Malformed_Throws(string line)
    {
        Assert.ThrowsAny<Exception>(() => FpgaProtocol.ParseChannel(line));
    }

    [Fact]
    public void BuildConfigureSequence_StillSendsSourcesAndFilters()
    {
        IReadOnlyList<string> commands = FpgaProtocol.BuildConfigureSequence(FpgaCounterSettings.Default);

        Assert.Contains("CH:SRC 1 1", commands);
        Assert.Contains("CH:SRC 2 3", commands);
        Assert.Contains("CH:FILT 1 20", commands);
        Assert.Contains("CH:FILT 2 20", commands);
        Assert.DoesNotContain(commands, command => command.StartsWith("*RST", StringComparison.Ordinal));
        Assert.All(commands, command => Assert.True(command.Length <= 63));
    }

    // ---------------- Simulador v1.3 tras *RST ----------------

    [Fact]
    public void Simulator_AfterRst_SourcesAre1And3AndFilterIsZero()
    {
        // Arrange
        using var board = new SimulatedFpgaTransport("COM5", new ManualTimeProvider());
        Send(board, "CH:FILT 1 20");
        Send(board, "CH:SRC 2 1");

        // Act
        Assert.Equal("OK", Send(board, "*RST"));

        // Assert
        Assert.Equal("CH1 SRC=1 EDGE=R FILT=0", Send(board, "CH? 1"));
        Assert.Equal("CH2 SRC=3 EDGE=R FILT=0", Send(board, "CH? 2"));
    }

    [Theory]
    [InlineData("CH:FILT 1 256")]
    [InlineData("CH:FILT 1 -1")]
    [InlineData("CH:FILT 5 20")]
    [InlineData("CH:SRC 1 12")]
    public void Simulator_OutOfRange_Err2(string command)
    {
        using var board = new SimulatedFpgaTransport("COM5", new ManualTimeProvider());

        Assert.Equal("ERR 2", Send(board, command));
    }

    [Fact]
    public void Simulator_ChannelCommandsAllowedInManual_GateRejected()
    {
        using var board = new SimulatedFpgaTransport("COM5", new ManualTimeProvider());
        board.SetMode(FpgaMode.Manual);
        board.ReadLine(TimeSpan.FromMilliseconds(200)); // !MODO MAN

        Assert.Equal("OK", Send(board, "CH:FILT 1 20"));
        Assert.Equal("ERR 3", Send(board, "GATE 1000 1,2"));
    }

    // ---------------- COM11 en las rutas nuevas ----------------

    [Theory]
    [InlineData("COM11")]
    [InlineData("com11")]
    [InlineData(" COM11 ")]
    [InlineData(@"\\.\COM11")]
    public async Task Com11_NeverOpened_AndNewPathsDoNotOpenPorts(string port)
    {
        // Arrange
        using var rig = new FpgaTestRig();

        // Act
        await Assert.ThrowsAnyAsync<Exception>(() => rig.Client.ConnectAsync(port, FpgaCounterSettings.Default));
        await Assert.ThrowsAsync<InstrumentException>(() => rig.Client.ApplyChannelAsync(FpgaCounterSettings.Default.Reference));
        await Assert.ThrowsAsync<InstrumentException>(() => new FpgaFilterTestRunner(rig.Client).RunAsync(TimeSpan.FromSeconds(1), null, CancellationToken.None));
        new FpgaFilterLimitMonitor().Report(FpgaCounterSettings.Default, 3e6, 3e6);

        // Assert
        Assert.Equal(0, rig.Factory.OpenAttempts);
        Assert.Null(rig.Factory.LastOpened);
    }

    // ---------------- Trazabilidad ----------------

    [Fact]
    public async Task Csv_DraftWithoutTrace_WithMeasuredFpgaRows_DoesNotClaimTheCurrentFilterAsTheMeasuredOne()
    {
        // QA6-001: un borrador v3.0 (sin FpgaConfigurations) se midió con el filtro de entonces (v3.0: 0). Si ahora la
        // placa tiene 200 ns, el CSV no debe afirmar «Filtro de ruido del FPGA, patrón [ns];200» como si se hubiera medido así.
        CalibrationDocument v30Draft = SeriesTestData.Both(points: 1, rows: 2);
        Assert.Empty(v30Draft.FpgaConfigurations);
        FpgaMeasurementTrace currentlyApplied = FpgaMeasurementTrace.From(FpgaCounterSettings.Default);
        IReadOnlyList<CounterExportInfo> counters =
        [
            new(CounterKind.Fca3100, "FCA", true, null),
            new(CounterKind.Fpga, "FPGA", true, 0, currentlyApplied),
        ];

        string[] lines = await CsvLinesAsync(v30Draft, counters, "v30.csv");

        Assert.DoesNotContain("Filtro de ruido del FPGA, patrón [ns];200", lines);
    }

    [Fact]
    public async Task Csv_DataTable_IsTheSameWithOrWithoutTrace_AndHeaderColumnsUnchanged()
    {
        CalibrationDocument plain = SeriesTestData.Both(points: 2, rows: 3);
        CalibrationDocument traced = plain with { FpgaConfigurations = [FpgaMeasurementTrace.From(FpgaCounterSettings.Default)] };
        IReadOnlyList<CounterExportInfo> counters = [new(CounterKind.Fca3100, "FCA", true, null), new(CounterKind.Fpga, "FPGA", true, 0)];

        string[] before = await CsvLinesAsync(plain, counters, "a.csv");
        string[] after = await CsvLinesAsync(traced, counters, "b.csv");

        // Desde la cabecera «Punto;» hasta las líneas del FPGA, que ahora van al final del archivo (decisión posterior a QA6).
        List<string> Table(string[] lines) => lines.SkipWhile(line => !line.StartsWith("Punto;", StringComparison.Ordinal))
            .TakeWhile(line => !line.StartsWith("Filtro de ruido del FPGA", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(Table(after));
        Assert.Equal(Table(before), Table(after));
        Assert.Equal(after.Length, before.Length);
    }

    [Fact]
    public async Task Excel_WithTwoTraces_WholeWorkbookIsValidOpenXml()
    {
        FpgaMeasurementTrace a = FpgaMeasurementTrace.From(FpgaCounterSettings.Default);
        FpgaMeasurementTrace b = FpgaMeasurementTrace.From(FpgaCounterSettings.Default with { UnderTest = FpgaCounterSettings.Default.UnderTest with { FilterCycles = 255, Edge = FpgaEdge.Both } });
        CalibrationDocument traced = SeriesTestData.Both(points: 2, rows: 2) with { FpgaConfigurations = [a, b] };
        string path = Path.Combine(_directory, "serie.xlsx");

        await new CalibrationFileExporter().ExportSeriesAsync(traced, Header, [new(CounterKind.Fca3100, "FCA", true, null), new(CounterKind.Fpga, "FPGA", true, 0)], path);

        using SpreadsheetDocument document = SpreadsheetDocument.Open(path, false);
        List<ValidationErrorInfo> errors = [.. new OpenXmlValidator(FileFormatVersions.Office2010).Validate(document)];
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors.Select(error => $"{error.Part?.Uri} {error.Path?.XPath}: {error.Description}")));
    }

    // ---------------- Panel: cerrar durante «Probar filtro» ----------------

    [Fact]
    public async Task Panel_ClosedDuringFilterTest_BoardIsStillRestored()
    {
        // Arrange
        using var rig = new FpgaTestRig();
        IFpgaCounterSettingsStore store = Substitute.For<IFpgaCounterSettingsStore>();
        store.LoadAsync(default).ReturnsForAnyArgs(FpgaCounterSettings.Default);
        IInstrumentSettingsAudit audit = Substitute.For<IInstrumentSettingsAudit>();
        IUiDispatcher dispatcher = Substitute.For<IUiDispatcher>();
        dispatcher.When(d => d.Post(Arg.Any<Action>())).Do(call => call.Arg<Action>()());
        var panel = new FpgaConnectionViewModel(rig.Client, store, audit, dispatcher, NullLogger<FpgaConnectionViewModel>.Instance, new FpgaFilterLimitMonitor());
        await panel.LoadCommand.ExecuteAsync(null);
        await panel.RefreshPortsCommand.ExecuteAsync(null);
        await panel.ConnectCommand.ExecuteAsync(null);
        Task run = panel.RunFilterTestCommand.ExecuteAsync(null);
        await FpgaTestRig.WaitUntilAsync(() => rig.Transport.Received.Any(command => command.StartsWith("GATE ", StringComparison.Ordinal)), "se abre la compuerta");

        // Act: el usuario cierra la ventana con la X (WindowService.ShowDialog → Dispose del ViewModel)
        panel.Dispose();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert: la placa queda como estaba y la prueba queda auditada (aunque el usuario no vea el resultado)
        Assert.Equal(3, rig.Transport.SourceOf(2));
        Assert.Equal(20, rig.Transport.FilterOf(1));
        await audit.Received(1).FpgaFilterTestedAsync(Arg.Any<FpgaFilterTestResult>(), Arg.Any<CancellationToken>());
    }

    private static readonly ExportHeader Header = new(new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero), "qa6", "FCA3100 SIM", IsSimulated: true);

    private static string? Send(SimulatedFpgaTransport board, string command)
    {
        board.WriteLine(command);
        return board.ReadLine(TimeSpan.FromMilliseconds(500));
    }

    private async Task<string[]> CsvLinesAsync(CalibrationDocument calibration, IReadOnlyList<CounterExportInfo> counters, string name)
    {
        string path = Path.Combine(_directory, name);
        await new CalibrationFileExporter().ExportSeriesAsync(calibration, Header, counters, path);
        return (await File.ReadAllTextAsync(path, Encoding.UTF8)).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
    }
}
