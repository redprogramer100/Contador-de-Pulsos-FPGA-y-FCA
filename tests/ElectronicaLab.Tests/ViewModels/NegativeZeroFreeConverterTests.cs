using System.Globalization;
using ElectronicaLab.Desktop.Converters;

namespace ElectronicaLab.Tests.ViewModels;

/// <summary>QA4-007: la diferencia de arranque nunca se escribe «−0,0 ms»; los demás valores no cambian.</summary>
public sealed class NegativeZeroFreeConverterTests
{
    private static readonly CultureInfo Spanish = CultureInfo.GetCultureInfo("es-ES");

    [Theory]
    [InlineData(-0.04, "0,0 ms")]
    [InlineData(0.0, "0,0 ms")]
    [InlineData(-0.05, "-0,1 ms")]
    [InlineData(-12.34, "-12,3 ms")]
    [InlineData(0.14, "0,1 ms")]
    public void Number_IsFormatted_WithoutNegativeZero(double value, string expected)
    {
        object text = new NegativeZeroFreeConverter().Convert(value, typeof(string), "0.0| ms", Spanish);

        Assert.Equal(expected, ((string)text).Replace('\u2212', '-'));
    }

    [Theory]
    [InlineData("Diferencia de arranque FPGA − FCA3100 (fila 5): -0,0 ms", "Diferencia de arranque FPGA − FCA3100 (fila 5): 0,0 ms")]
    [InlineData("Diferencia de arranque FPGA − FCA3100 (fila 5): −0,0 ms", "Diferencia de arranque FPGA − FCA3100 (fila 5): 0,0 ms")]
    [InlineData("Arranque -0,05 ms", "Arranque -0,05 ms")]
    [InlineData("Arranque -10,0 ms", "Arranque -10,0 ms")]
    [InlineData("Arranque -0.000 ms", "Arranque 0.000 ms")]
    public void Text_LosesOnlyTheSignOfZero(string input, string expected) =>
        Assert.Equal(expected, new NegativeZeroFreeConverter().Convert(input, typeof(string), null, Spanish));

    [Fact]
    public void Null_GivesEmptyText() =>
        Assert.Equal(string.Empty, new NegativeZeroFreeConverter().Convert(null, typeof(string), "0.0| ms", Spanish));
}
