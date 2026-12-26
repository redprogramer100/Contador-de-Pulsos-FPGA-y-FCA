using System.Globalization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Fpga;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>Líneas reales de la guía del contador (firmware v1.2/v1.3: la v1.3 no cambia los formatos, §3–§5) y casos límite (NAN, ERR, 40 bits, 9 decimales).</summary>
public sealed class FpgaProtocolTests
{
    [Theory]
    [InlineData("CNT T=1.205330100 C1=0 C2=0 C3=0 C4=0", "1.205330100", 0L, 0L)]
    [InlineData("FIN T=120.000000000 C1=3599940 C2=0 C3=0 C4=0", "120.000000000", 3599940L, 0L)]
    [InlineData("!FIN T=120.000000000 C1=3599940 C2=0 C3=0 C4=0", "120.000000000", 3599940L, 0L)]
    [InlineData("CNT T=0.000000010 C1=1099511627775 C2=7", "0.000000010", 1099511627775L, 7L)]
    public void ParseCounts_RealLines(string line, string seconds, long c1, long c2)
    {
        FpgaCounts counts = FpgaProtocol.ParseCounts(line);

        Assert.Equal(decimal.Parse(seconds, CultureInfo.InvariantCulture), counts.ElapsedSeconds);
        Assert.Equal(c1, counts.Channel1);
        Assert.Equal(c2, counts.Channel2);
    }

    [Fact]
    public void ParseCounts_KeepsAllNineDecimals_EvenWithACommaCulture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("es-BO");

            FpgaCounts counts = FpgaProtocol.ParseCounts("CNT T=123.456789012 C1=1 C2=2 C3=3 C4=4");

            Assert.Equal(123.456789012m, counts.ElapsedSeconds);
            Assert.Equal("123.456789012", counts.ElapsedSeconds.ToString(CultureInfo.InvariantCulture));
            Assert.Equal((1L, 2L, 3L, 4L), (counts.Channel1, counts.Channel2, counts.Channel3, counts.Channel4));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ParseCounts_EightChannelFirmware_KeepsFirstFour()
    {
        FpgaCounts counts = FpgaProtocol.ParseCounts("FIN T=1.000000000 C1=1 C2=2 C3=3 C4=4 C5=5 C6=6 C7=7 C8=8");

        Assert.Equal(4, counts.Channel4);
    }

    [Theory]
    [InlineData("CNT T=1.2 C1=0")]                                  // menos de 9 decimales
    [InlineData("CNT T=1.205330100")]                               // sin canales
    [InlineData("CNT T=1.205330100 C1=1099511627776")]              // más de 40 bits
    [InlineData("CNT T=1.205330100 C1=1 C1=2")]                     // canal repetido
    [InlineData("CNT T=1,205330100 C1=0")]                          // coma decimal
    [InlineData("OK")]
    [InlineData("")]
    public void ParseCounts_Malformed_InvalidResponse(string line)
    {
        var ex = Assert.Throws<InstrumentException>(() => FpgaProtocol.ParseCounts(line));

        Assert.Equal(InstrumentErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public void ParseFrequency_RealLine_UsesNAndMForMoreDecimals()
    {
        FpgaFrequency frequency = FpgaProtocol.ParseFrequency("FRQ1=29999.499 N=29999 M=99998338");

        Assert.Equal(1, frequency.Channel);
        Assert.Equal(29999, frequency.Edges);
        Assert.Equal(99998338, frequency.Cycles);
        Assert.Equal(29999 * 1e8 / 99998338, frequency.Hz!.Value, 9);
        Assert.Equal(29999.499, frequency.Hz.Value, 3);
    }

    [Fact]
    public void ParseFrequency_Nan_IsNoSignal()
    {
        FpgaFrequency frequency = FpgaProtocol.ParseFrequency("FRQ2=NAN");

        Assert.Equal(2, frequency.Channel);
        Assert.Null(frequency.Hz);
        Assert.Null(frequency.Edges);
    }

    [Fact]
    public void ParseStatus_RealLine()
    {
        FpgaStatus status = FpgaProtocol.ParseStatus("STAT EST=FIN MODO=AUTO CH=1,2 T=10.000000000 REST=0 ALM=00000010");

        Assert.Equal(FpgaMeasurementState.Finished, status.State);
        Assert.Equal(FpgaMode.Auto, status.Mode);
        Assert.Equal([1, 2], status.ActiveChannels);
        Assert.Equal(10m, status.ElapsedSeconds);
        Assert.Equal(0, status.RemainingMilliseconds);
        Assert.Equal(FpgaAlarms.SignalLoss, status.Alarms);
    }

    [Theory]
    [InlineData("STAT EST=IDLE MODO=MAN CH= T=0.000000000 REST=0 ALM=00000000", FpgaMeasurementState.Idle, FpgaMode.Manual)]
    [InlineData("STAT EST=ARM MODO=AUTO CH=1 T=0.000000000 REST=5000 ALM=00000000", FpgaMeasurementState.Armed, FpgaMode.Auto)]
    [InlineData("STAT EST=CONT MODO=AUTO CH=1,3,4 T=1.500000000 REST=500 ALM=00000000", FpgaMeasurementState.Counting, FpgaMode.Auto)]
    public void ParseStatus_AllStates(string line, FpgaMeasurementState state, FpgaMode mode)
    {
        FpgaStatus status = FpgaProtocol.ParseStatus(line);

        Assert.Equal(state, status.State);
        Assert.Equal(mode, status.Mode);
    }

    [Theory]
    [InlineData("ALM 00000010", FpgaAlarms.SignalLoss)]
    [InlineData("!ALM 00100001", FpgaAlarms.PllUnlocked | FpgaAlarms.CounterOverflow)]
    [InlineData("ALM 11011100", FpgaAlarms.UartReceiveError | FpgaAlarms.InvalidCommand | FpgaAlarms.TransmitBufferFull)]
    [InlineData("ALM 00000000", FpgaAlarms.None)]
    public void ParseAlarmLine_BitsB7LeftB0Right_UnusedBitsIgnored(string line, FpgaAlarms expected)
    {
        Assert.Equal(expected, FpgaProtocol.ParseAlarmLine(line));
    }

    [Fact]
    public void ParseSpontaneousMessages()
    {
        Assert.Equal(FpgaMode.Manual, FpgaProtocol.ParseModeMessage("!MODO MAN"));
        Assert.Equal(FpgaMode.Auto, FpgaProtocol.ParseModeMessage("!MODO AUTO"));
        Assert.Null(FpgaProtocol.ParseModeMessage("!WARN REST=1000"));
        Assert.Equal(1000, FpgaProtocol.ParseWarning("!WARN REST=1000"));
        Assert.True(FpgaProtocol.IsSpontaneous("!FIN T=1.000000000 C1=0"));
        Assert.False(FpgaProtocol.IsSpontaneous("OK"));
    }

    [Fact]
    public void ParseChannel_RealLine()
    {
        (int channel, int source, FpgaEdge edge, int filter) = FpgaProtocol.ParseChannel("CH1 SRC=1 EDGE=R FILT=0");

        Assert.Equal((1, 1, FpgaEdge.Rising, 0), (channel, source, edge, filter));
    }

    [Theory]
    [InlineData("ERR 1", FpgaErrorCode.UnknownCommand, InstrumentErrorKind.InstrumentRejected)]
    [InlineData("ERR 2", FpgaErrorCode.InvalidArgument, InstrumentErrorKind.InstrumentRejected)]
    [InlineData("ERR 3", FpgaErrorCode.ManualMode, InstrumentErrorKind.InvalidState)]
    [InlineData("ERR 4", FpgaErrorCode.Busy, InstrumentErrorKind.InvalidState)]
    [InlineData("ERR 5", FpgaErrorCode.LineTooLong, InstrumentErrorKind.InstrumentRejected)]
    public void ParseError_AllCodes(string line, FpgaErrorCode code, InstrumentErrorKind kind)
    {
        Assert.True(FpgaProtocol.TryParseError(line, out FpgaErrorCode parsed));
        Assert.Equal(code, parsed);
        Assert.Equal(kind, FpgaProtocol.ErrorKind(code));
        Assert.False(string.IsNullOrWhiteSpace(FpgaProtocol.ErrorMessage(code, "GATE 1000 1,2")));
        Assert.False(FpgaProtocol.TryParseError("OK", out _));
    }

    [Fact]
    public void Identity_OnlyTheIbmetroCounterIsAccepted()
    {
        Assert.True(FpgaProtocol.IsCounterIdentity("IBMETRO,CONTADOR-FPGA,EP2C5T144,1.0"));
        Assert.False(FpgaProtocol.IsCounterIdentity("Tektronix,FCA3100,SIM00001,V1.30"));
        Assert.False(FpgaProtocol.IsCounterIdentity(null));
    }

    [Fact]
    public void Gate_BuildsCommand_AndChecksRange()
    {
        Assert.Equal("GATE 60000 1,2", FpgaProtocol.Gate(60000, [1, 2]));
        Assert.Equal("GATE 2592000000 3,4", FpgaProtocol.Gate(2_592_000_000, [3, 4]));
        Assert.Throws<ArgumentOutOfRangeException>(() => FpgaProtocol.Gate(0, [1, 2]));
        Assert.Throws<ArgumentOutOfRangeException>(() => FpgaProtocol.Gate(2_592_000_001, [1, 2]));
        Assert.Throws<ArgumentException>(() => FpgaProtocol.Gate(1000, [1, 1]));
        Assert.Throws<ArgumentException>(() => FpgaProtocol.Gate(1000, [5]));
    }

    [Fact]
    public void ConfigureSequence_Default_SendsBncAt5VSourcesFirst_AndRecommendedFilter()
    {
        IReadOnlyList<string> commands = FpgaProtocol.BuildConfigureSequence(FpgaCounterSettings.Default);

        // v1.3: CH:SRC 1 1 / 2 3 ya son los de encendido pero se envían (inocuo); el filtro de 200 ns es imprescindible.
        Assert.Equal(
            ["CH:SRC 1 1", "CH:SRC 2 3", "CH:EDGE 1 R", "CH:FILT 1 20", "CH:EDGE 2 R", "CH:FILT 2 20", "FREQ:GATE 1000", "GATE:DEL 0", "ALM:CLR"],
            commands);
        Assert.All(commands, command => Assert.True(command.Length <= FpgaProtocol.MaxCommandLength));
    }

    [Fact]
    public void Default_UsesFirmwareV13SourcesAndTwentyCycleFilter()
    {
        FpgaCounterSettings d = FpgaCounterSettings.Default;

        Assert.Equal((1, 3), (d.Reference.Source, d.UnderTest.Source));
        Assert.Equal((20, 20), (d.Reference.FilterCycles, d.UnderTest.FilterCycles));
    }

    [Fact]
    public void ChannelSequence_SendsSourceEdgeAndFilterOfOneChannel()
    {
        IReadOnlyList<string> commands = FpgaProtocol.BuildChannelSequence(new FpgaChannelSettings(2, "IBP", 1, FpgaEdge.Falling, 255));

        Assert.Equal(["CH:SRC 2 1", "CH:EDGE 2 F", "CH:FILT 2 255"], commands);
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(5, 1, 0)]
    [InlineData(1, 12, 0)]
    [InlineData(1, -1, 0)]
    [InlineData(1, 1, 256)]
    [InlineData(1, 1, -1)]
    public void ChannelSequence_OutOfRange_Throws(int channel, int source, int filter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FpgaProtocol.BuildChannelSequence(new FpgaChannelSettings(channel, "C", source, FpgaEdge.Rising, filter)));
    }

    [Fact]
    public void Validator_Default_IsValid()
    {
        Assert.True(FpgaCounterSettingsValidator.Validate(FpgaCounterSettings.Default).IsValid);
    }

    [Theory]
    [InlineData(1000.1)]
    [InlineData(-1000.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Validator_PpmOutOfRange_Error(double ppm)
    {
        Assert.False(FpgaCounterSettingsValidator.Validate(FpgaCounterSettings.Default with { TimeBaseCorrectionPpm = ppm }).IsValid);
    }

    [Fact]
    public void Validator_ChannelAndSourceRules()
    {
        FpgaCounterSettings d = FpgaCounterSettings.Default;
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { UnderTest = d.UnderTest with { Channel = 1 } }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { UnderTest = d.UnderTest with { Source = 1 } }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { Reference = d.Reference with { Source = 12 } }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { Reference = d.Reference with { FilterCycles = 256 } }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { Reference = d.Reference with { Edge = FpgaEdge.Off } }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { FrequencyGateMilliseconds = 40_001 }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { ValidationTolerancePpm = 0 }).IsValid);
        Assert.False(FpgaCounterSettingsValidator.Validate(d with { LastPortName = "COM11" }).IsValid);

        FpgaSettingsValidationResult both = FpgaCounterSettingsValidator.Validate(d with { Reference = d.Reference with { Edge = FpgaEdge.Both } });
        Assert.True(both.IsValid);
        Assert.Single(both.Warnings);
    }
}
