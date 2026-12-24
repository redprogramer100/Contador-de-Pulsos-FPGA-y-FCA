using System.Globalization;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Tests.Instruments.Fpga;

/// <summary>Conversiones del filtro de ruido (guía del firmware v1.3 §3.5) y textos de la placa.</summary>
public sealed class FpgaNoiseFilterTests : IDisposable
{
    private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

    public FpgaNoiseFilterTests()
    {
        CultureInfo.CurrentCulture = new CultureInfo("es-ES");
    }

    public void Dispose() => CultureInfo.CurrentCulture = _previous;

    [Theory]
    [InlineData(0, 0)]
    [InlineData(20, 200)]
    [InlineData(255, 2550)]
    public void ToNanoseconds_IsTenNanosecondsPerCycle(int cycles, int expected)
    {
        Assert.Equal(expected, FpgaNoiseFilter.ToNanoseconds(cycles));
    }

    [Theory]
    [InlineData(0, 50e6)]
    [InlineData(10, 5e6)]
    [InlineData(20, 2.5e6)]
    [InlineData(100, 500e3)]
    public void MaxFrequencyHz_MatchesTheGuideTable(int cycles, double expected)
    {
        Assert.Equal(expected, FpgaNoiseFilter.MaxFrequencyHz(cycles), 6);
    }

    [Fact]
    public void MaxFrequencyHz_At255_IsAbout196kHz()
    {
        Assert.Equal(196_078, FpgaNoiseFilter.MaxFrequencyHz(255), 0);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    public void Conversions_OutOfRange_Throw(int cycles)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => FpgaNoiseFilter.ToNanoseconds(cycles));
        Assert.Throws<ArgumentOutOfRangeException>(() => FpgaNoiseFilter.MaxFrequencyHz(cycles));
    }

    [Theory]
    [InlineData(200, 20)]
    [InlineData(204, 20)]
    [InlineData(205, 21)]
    [InlineData(-50, 0)]
    [InlineData(9999, 255)]
    public void CyclesFromNanoseconds_RoundsAndClamps(double ns, int expected)
    {
        Assert.Equal(expected, FpgaNoiseFilter.CyclesFromNanoseconds(ns));
    }

    [Theory]
    [InlineData("200", 20)]
    [InlineData(" 200 ns ", 20)]
    [InlineData("205,4", 21)]
    [InlineData("205.4", 21)]
    [InlineData("0", 0)]
    [InlineData("2550", 255)]
    public void TryParseNanoseconds_Valid_RoundsToCycles(string text, int expected)
    {
        Assert.True(FpgaNoiseFilter.TryParseNanoseconds(text, out int cycles, out string? error));
        Assert.Equal(expected, cycles);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-10")]
    [InlineData("2560")]
    [InlineData(null)]
    public void TryParseNanoseconds_Invalid_GivesAMessage(string? text)
    {
        Assert.False(FpgaNoiseFilter.TryParseNanoseconds(text, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
    }

    [Theory]
    [InlineData(0, "máx. ≈ 50 MHz")]
    [InlineData(20, "máx. ≈ 2,5 MHz")]
    [InlineData(100, "máx. ≈ 500 kHz")]
    [InlineData(255, "máx. ≈ 196 kHz")]
    public void DescribeMaxFrequency_IsFriendly(int cycles, string expected)
    {
        Assert.Equal(expected, FpgaNoiseFilter.DescribeMaxFrequency(cycles));
    }

    [Theory]
    [InlineData(0, "Apagado")]
    [InlineData(20, "200 ns")]
    [InlineData(100, "1 µs")]
    [InlineData(255, "2,55 µs")]
    public void DescribeDuration_IsFriendly(int cycles, string expected)
    {
        Assert.Equal(expected, FpgaNoiseFilter.DescribeDuration(cycles));
    }

    [Fact]
    public void Presets_FollowTheGuide()
    {
        Assert.Equal([0, 10, 20, 100, null], FpgaNoiseFilter.Presets.Select(preset => preset.Cycles));
        Assert.Contains("recomendado", FpgaNoiseFilter.Presets[2].Label, StringComparison.Ordinal);
        Assert.True(FpgaNoiseFilter.Presets[^1].IsCustom);
    }

    [Theory]
    [InlineData(1_250_000.0, 20, false)]
    [InlineData(1_250_001.0, 20, true)]
    [InlineData(250.0, 255, false)]
    [InlineData(double.NaN, 20, false)]
    public void IsNearLimit_AboveHalfTheMaxFrequency(double hz, int cycles, bool expected)
    {
        Assert.Equal(expected, FpgaNoiseFilter.IsNearLimit(hz, cycles));
    }

    [Fact]
    public void IsNearLimit_WithoutMeasurement_IsFalse()
    {
        Assert.False(FpgaNoiseFilter.IsNearLimit(null, 20));
    }

    [Theory]
    [InlineData(0, "BNC1 3,3 V")]
    [InlineData(1, "BNC1 5 V")]
    [InlineData(2, "BNC2 3,3 V")]
    [InlineData(3, "BNC2 5 V")]
    [InlineData(4, "RJ3 S++")]
    [InlineData(7, "RJ3 S_DIF_REG")]
    [InlineData(8, "RJ4 S++")]
    [InlineData(10, "RJ4 S_DIF")]
    [InlineData(12, "fuente 12")]
    public void DescribeSource_UsesConnectorNames(int source, string expected)
    {
        Assert.Equal(expected, FpgaBoardDescriptions.DescribeSource(source));
    }

    [Fact]
    public void DescribeBoard_ListsFirmwareAndBothChannels()
    {
        string text = FpgaBoardDescriptions.DescribeBoard(
            "1.0",
            [new FpgaChannelSettings(1, "Patrón", 1, FpgaEdge.Rising, 20), new FpgaChannelSettings(2, "IBP", 3, FpgaEdge.Rising, 0)]);

        Assert.Equal("Firmware 1.0 · CH1 BNC1 5 V · flanco subida · filtro 200 ns | CH2 BNC2 5 V · flanco subida · sin filtro", text);
    }

    [Fact]
    public void DescribeFilterLimits_OnlyWarnsTheChannelNearItsLimit()
    {
        FpgaCounterSettings settings = FpgaCounterSettings.Default;

        string? warning = FpgaBoardDescriptions.DescribeFilterLimits(settings, 2e6, 250);

        Assert.NotNull(warning);
        Assert.Contains("Patrón (C1)", warning, StringComparison.Ordinal);
        Assert.Contains("2,5 MHz", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("IBP", warning, StringComparison.Ordinal);
        Assert.Null(FpgaBoardDescriptions.DescribeFilterLimits(settings, 250, 252));
    }

    [Fact]
    public void Monitor_RaisesChangedOnlyWhenTheWarningChanges()
    {
        var monitor = new FpgaFilterLimitMonitor();
        int changes = 0;
        monitor.Changed += (_, _) => changes++;

        monitor.Report(FpgaCounterSettings.Default, 2e6, null);
        monitor.Report(FpgaCounterSettings.Default, 2e6, null);
        Assert.True(monitor.HasWarning);
        monitor.Clear();

        Assert.False(monitor.HasWarning);
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData(10_000, 10_000, true)]
    [InlineData(10_000, 9_999, true)]
    [InlineData(10_000, 10_001, true)]
    [InlineData(10_050, 10_000, false)]
    [InlineData(10_000, 10_050, false)]
    [InlineData(0, 0, false)]
    public void Evaluator_PassesWithinOneCount(long unfiltered, long filtered, bool expected)
    {
        (bool passes, string verdict) = FpgaFilterTestEvaluator.Evaluate(unfiltered, filtered, 20);

        Assert.Equal(expected, passes);
        Assert.False(string.IsNullOrWhiteSpace(verdict));
    }

    [Fact]
    public void Evaluator_ExtraCountsWithoutFilter_ExplainsShortPulses()
    {
        (_, string verdict) = FpgaFilterTestEvaluator.Evaluate(10_050, 10_000, 20);

        Assert.Contains("más cortos que 200 ns", verdict, StringComparison.Ordinal);
        Assert.Contains("osciloscopio", verdict, StringComparison.Ordinal);
    }

    [Fact]
    public void Evaluator_Pass_SaysTheFilterDoesNotLosePulses()
    {
        Assert.StartsWith("El filtro no pierde pulsos", FpgaFilterTestEvaluator.Evaluate(5, 5, 20).Verdict, StringComparison.Ordinal);
    }
}
