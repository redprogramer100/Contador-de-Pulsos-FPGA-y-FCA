using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Fca3100;

namespace ElectronicaLab.Tests.Instruments;

public sealed class Fca3100ScpiAndValidationTests
{
    [Fact]
    public void ArmSequence_Defaults_TotalizesBothChannelsWithGateClosed()
    {
        IReadOnlyList<string> commands = Fca3100Scpi.BuildArmSequence(Fca3100Settings.Default);

        Assert.Equal(
            [
                "*RST", "*CLS", "CONF:TOT:CONT (@1),(@2)",
                "INP:ATT 1", "INP:IMP 1E6", "INP:COUP DC", "INP:LEV:AUTO OFF", "INP:LEV 2.5", "INP:SLOP POS", "INP:FILT OFF", "INP:FILT:DIG OFF",
                "INP2:ATT 1", "INP2:IMP 1E6", "INP2:COUP DC", "INP2:LEV:AUTO OFF", "INP2:LEV 2.5", "INP2:SLOP POS", "INP2:FILT OFF", "INP2:FILT:DIG OFF",
                "FORM ASC", "INIT:CONT ON", "TOT:GATE OFF",
            ],
            commands);
    }

    [Fact]
    public void ArmSequence_FrequencyOnB_With12V_DigitalFilterAnd50Ohm()
    {
        Fca3100Settings settings = Fca3100Settings.Default with
        {
            Mode = Fca3100Mode.Frequency,
            FrequencyInput = CounterInput.B,
            ApertureSeconds = 0.5,
            ChannelB = ChannelInputSettings.DefaultFor("IBP") with
            {
                Range = SignalRange.ZeroToTwelveVolts, TriggerLevelVolts = 6, Impedance = InputImpedance.FiftyOhm,
                Slope = TriggerSlope.Negative, DigitalFilter = true, DigitalFilterMaxHz = 2000,
            },
        };

        IReadOnlyList<string> commands = Fca3100Scpi.BuildArmSequence(settings);

        Assert.Contains("CONF:FREQ (@2)", commands);
        Assert.Contains("ACQ:APER 0.5", commands);
        Assert.Contains("INIT:CONT OFF", commands);
        Assert.DoesNotContain("TOT:GATE OFF", commands);
        Assert.True(commands.ToList().IndexOf("INP2:ATT 10") < commands.ToList().IndexOf("INP2:LEV 6"), "La atenuación va antes que el nivel.");
        Assert.Contains("INP2:IMP 50", commands);
        Assert.Contains("INP2:SLOP NEG", commands);
        Assert.True(commands.ToList().IndexOf("INP2:FILT:DIG:FREQ 2000") < commands.ToList().IndexOf("INP2:FILT:DIG ON"));
    }

    [Theory]
    [InlineData("0,\"No error\"", true)]
    [InlineData("+0,\"No error\"", true)]
    [InlineData("-222,\"Data out of range\"", false)]
    [InlineData("", false)]
    public void IsNoError_ParsesErrorCode(string response, bool expected) => Assert.Equal(expected, Fca3100Scpi.IsNoError(response));

    [Fact]
    public void ParseTotalize_ReadsAAndB()
    {
        (long a, long b) = Fca3100Scpi.ParseTotalize("+1.25000000000E+002,+1.26000000000E+002");

        Assert.Equal(125, a);
        Assert.Equal(126, b);
    }

    [Theory]
    [InlineData("12")]
    [InlineData("abc,1")]
    [InlineData("-1,5")]
    public void ParseTotalize_InvalidResponse_Throws(string response)
    {
        var ex = Assert.Throws<InstrumentException>(() => Fca3100Scpi.ParseTotalize(response));
        Assert.Equal(InstrumentErrorKind.InvalidResponse, ex.Kind);
    }

    [Fact]
    public void ParseFrequency_ScpiNaN_IsNull() => Assert.Null(Fca3100Scpi.ParseFrequency("9.91E+37"));

    [Fact]
    public void ParseFrequency_Number() => Assert.Equal(250.125, Fca3100Scpi.ParseFrequency("+2.50125000000E+002"));

    [Theory]
    [InlineData("USB0::0x0699::0x3001::C012345::INSTR", true)]
    [InlineData("USB0::0x699::0x3001::C012345::INSTR", true)]
    [InlineData("USB0::0x0957::0x1755::MY1::INSTR", false)]
    [InlineData("GPIB0::10::INSTR", false)]
    [InlineData("", false)]
    public void IsTektronixUsb_FiltersByVendorId(string resource, bool expected) => Assert.Equal(expected, Fca3100Scpi.IsTektronixUsb(resource));

    [Fact]
    public void Identity_Parse_ReadsFourFields()
    {
        InstrumentIdentity identity = InstrumentIdentity.Parse("Tektronix,FCA3100,C010203,V1.30, 2012");

        Assert.Equal("FCA3100", identity.Model);
        Assert.Equal("C010203", identity.SerialNumber);
        Assert.Equal("V1.30,2012", identity.Firmware);
    }

    [Fact]
    public void Identity_Parse_Garbage_Throws() =>
        Assert.Equal(InstrumentErrorKind.InvalidResponse, Assert.Throws<InstrumentException>(() => InstrumentIdentity.Parse("hola")).Kind);

    [Fact]
    public void Validator_Defaults_AreValidWithoutWarnings()
    {
        Fca3100ValidationResult result = Fca3100SettingsValidator.Validate(Fca3100Settings.Default);

        Assert.True(result.IsValid);
        Assert.Empty(result.Warnings);
        Assert.Equal(1, Fca3100Settings.Default.ChannelA.Attenuation);
        Assert.Equal("Patrón", Fca3100Settings.Default.ChannelA.Role);
        Assert.Equal("IBP", Fca3100Settings.Default.ChannelB.Role);
        Assert.Equal(0.1, Fca3100Settings.Default.ApertureSeconds);
    }

    [Fact]
    public void Validator_LevelAbove5VAt1x_IsError_ButValidAt10x()
    {
        Fca3100Settings at1x = Fca3100Settings.Default with { ChannelA = Fca3100Settings.Default.ChannelA with { TriggerLevelVolts = 6 } };
        Fca3100Settings at10x = Fca3100Settings.Default with
        {
            ChannelA = Fca3100Settings.Default.ChannelA with { TriggerLevelVolts = 6, Range = SignalRange.ZeroToTwelveVolts },
        };

        Assert.False(Fca3100SettingsValidator.Validate(at1x).IsValid);
        Assert.True(Fca3100SettingsValidator.Validate(at10x).IsValid);
        Assert.Equal(10, at10x.ChannelA.Attenuation);
    }

    [Fact]
    public void Validator_FiftyOhm_IsWarningNotError()
    {
        Fca3100Settings settings = Fca3100Settings.Default with { ChannelB = Fca3100Settings.Default.ChannelB with { Impedance = InputImpedance.FiftyOhm } };

        Fca3100ValidationResult result = Fca3100SettingsValidator.Validate(settings);

        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, warning => warning.Contains("12 Vrms", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(1001.0)]
    [InlineData(double.NaN)]
    public void Validator_ApertureOutOfRange_InFrequencyMode_IsError(double aperture)
    {
        Fca3100Settings settings = Fca3100Settings.Default with { Mode = Fca3100Mode.Frequency, ApertureSeconds = aperture };

        Assert.False(Fca3100SettingsValidator.Validate(settings).IsValid);
    }

    [Fact]
    public void Validator_DigitalFilterOutOfRange_IsError()
    {
        Fca3100Settings settings = Fca3100Settings.Default with
        {
            ChannelA = Fca3100Settings.Default.ChannelA with { DigitalFilter = true, DigitalFilterMaxHz = 0.5 },
        };

        Assert.False(Fca3100SettingsValidator.Validate(settings).IsValid);
    }
}
