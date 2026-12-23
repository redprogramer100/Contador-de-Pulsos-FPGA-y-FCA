using ElectronicaLab.Domain.Measurement;

namespace ElectronicaLab.Tests.Measurement;

public sealed class CalibrationFactorsTests
{
    [Fact]
    public void EnsureValid_PositiveFiniteFactors_DoesNotThrow()
    {
        // Arrange
        var factors = new CalibrationFactors(100.5, 0.000001);

        // Act
        Exception? error = Record.Exception(factors.EnsureValid);

        // Assert
        Assert.Null(error);
        Assert.True(factors.IsValid);
    }

    [Theory]
    [InlineData(0.0, 100.0)]
    [InlineData(-5.0, 100.0)]
    [InlineData(100.0, double.NaN)]
    [InlineData(100.0, double.PositiveInfinity)]
    public void EnsureValid_ZeroNegativeOrNotFinite_Throws(double reference, double underTest)
    {
        // Arrange
        var factors = new CalibrationFactors(reference, underTest);

        // Act / Assert
        Assert.False(factors.IsValid);
        Assert.Throws<ArgumentOutOfRangeException>(factors.EnsureValid);
    }
}
