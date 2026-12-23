using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Tests.Series;

/// <summary>Reglas de la serie: números escritos, fórmulas de fila, validación de inicio y de «Siguiente».</summary>
public sealed class SeriesRulesTests
{
    [Theory]
    [InlineData("100,5", 100.5)]
    [InlineData("100.5", 100.5)]
    [InlineData(" 7 ", 7)]
    [InlineData("0,001", 0.001)]
    public void DecimalText_AcceptsCommaOrPoint(string text, double expected)
    {
        Assert.True(DecimalText.TryParse(text, out double value));

        Assert.Equal(expected, value, 9);
    }

    [Theory]
    [InlineData("")]
    [InlineData("1.000,5")]
    [InlineData("1e3")]
    [InlineData("abc")]
    [InlineData("-5")]
    [InlineData(null)]
    public void DecimalText_RejectsAmbiguousOrInvalidText(string? text)
    {
        Assert.False(DecimalText.TryParse(text, out _));
    }

    [Fact]
    public void DecimalText_NegativeAllowedOnlyWhenAsked()
    {
        Assert.Equal(-2.5, DecimalText.ParseOrNull("-2,5", allowNegative: true));
    }

    [Fact]
    public void RowCalculator_AppliesSpreadsheetFormulas()
    {
        RowComputation row = RowCalculator.Compute(30_000, 30_300, 120, 100, 101);

        Assert.Equal(300, row.ReferenceQuantity, 9);
        Assert.Equal(300, row.UnderTestVolumeLiters, 9);
        Assert.Equal(150, row.ReferenceFlowPerMinute, 9);
        Assert.Equal(150, row.UnderTestFlowLitersPerMinute, 9);
        Assert.Equal(250, row.ReferenceFrequencyByCountHz, 9);
        Assert.Equal(252.5, row.UnderTestFrequencyByCountHz, 9);
    }

    [Theory]
    [InlineData(0, 100)]
    [InlineData(-1, 100)]
    [InlineData(120, 0)]
    [InlineData(double.NaN, 100)]
    public void RowCalculator_InvalidTimeOrKFactor_Throws(double gate, double kFactor)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RowCalculator.Compute(1, 1, gate, kFactor, 100));
    }

    [Fact]
    public void SettingsValidator_AllValid_ReturnsNoProblems()
    {
        Assert.Empty(SeriesSettingsValidator.Validate("100,5", "99.8", "120", "5"));
    }

    [Fact]
    public void SettingsValidator_EverythingMissing_ListsEachField()
    {
        IReadOnlyList<string> problems = SeriesSettingsValidator.Validate("", " ", null, "");

        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, problem => problem.Contains("KF del patrón", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("KF del IBP", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("tiempo de medición", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("número de medidas", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("0", "100", "120", "5")]
    [InlineData("100", "1.000,5", "120", "5")]
    [InlineData("100", "100", "0,1", "5")]
    [InlineData("100", "100", "4000", "5")]
    [InlineData("100", "100", "120", "0")]
    [InlineData("100", "100", "120", "31")]
    [InlineData("100", "100", "120", "2,5")]
    public void SettingsValidator_OutOfRangeOrInvalid_ReportsOneProblem(string kfp, string kfm, string gate, string rows)
    {
        Assert.Single(SeriesSettingsValidator.Validate(kfp, kfm, gate, rows));
    }

    [Theory]
    [InlineData(InstrumentConnectionState.Disconnected, "no está conectado")]
    [InlineData(InstrumentConnectionState.Connected, "sin armar")]
    [InlineData(InstrumentConnectionState.Error, "en error")]
    public void DescribeInstrumentProblem_ExplainsWhatIsMissing(InstrumentConnectionState state, string expected)
    {
        Assert.Contains(expected, SeriesSettingsValidator.DescribeInstrumentProblem(state, "cable"), StringComparison.Ordinal);
    }

    [Fact]
    public void DescribeInstrumentProblem_Armed_IsNull()
    {
        Assert.Null(SeriesSettingsValidator.DescribeInstrumentProblem(InstrumentConnectionState.Armed, null));
    }

    [Fact]
    public void CompletionValidator_AllRowsComplete_CanAdvance()
    {
        Assert.Empty(SeriesCompletionValidator.Validate(SeriesTestData.Completed(CalibrationMethod.MassVolume)));
    }

    [Fact]
    public void CompletionValidator_NoRowMeasured_AsksToStart()
    {
        var series = new SeriesDocument(SeriesTestData.Settings(), [SeriesTestData.PendingRow(1)], false);

        string problem = Assert.Single(SeriesCompletionValidator.Validate(series));

        Assert.Contains("Iniciar", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void CompletionValidator_ListsRowsAndFieldsThatAreMissing()
    {
        SeriesDocument complete = SeriesTestData.Completed(CalibrationMethod.MassVolume);
        var rows = complete.Rows.ToList();
        rows[1] = rows[1] with { ReferenceTemperatureCelsius = null, UnderTestPressureKilopascal = -3 };
        SeriesDocument series = complete with { Rows = rows };

        string problem = Assert.Single(SeriesCompletionValidator.Validate(series));

        Assert.StartsWith("Fila 2:", problem, StringComparison.Ordinal);
        Assert.Contains("Temperatura patrón", problem, StringComparison.Ordinal);
        Assert.Contains("Presión IBP", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("Temperatura IBP", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void CompletionValidator_MassVolumeWithoutDensity_AsksForTheSeriesDensityOnce()
    {
        // Arrange
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.MassVolume) with { ReferenceDensity = null };

        // Act
        string problem = Assert.Single(SeriesCompletionValidator.Validate(series));

        // Assert
        Assert.Contains("densidad del patrón", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("Fila", problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(50.0)]
    [InlineData(1500.1)]
    public void CompletionValidator_MassVolumeDensityOutOfRange_IsReported(double density)
    {
        // Arrange
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.MassVolume) with { ReferenceDensity = density };

        // Act
        string problem = Assert.Single(SeriesCompletionValidator.Validate(series));

        // Assert
        Assert.Contains("no es válida", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void CompletionValidator_VolumeVolume_DoesNotNeedDensity()
    {
        Assert.Empty(SeriesCompletionValidator.Validate(SeriesTestData.Completed(CalibrationMethod.VolumeVolume)));
    }

    [Fact]
    public void CompletionValidator_PendingRows_AreReported()
    {
        SeriesDocument complete = SeriesTestData.Completed();
        SeriesDocument series = complete with { Rows = [.. complete.Rows, SeriesTestData.PendingRow(4)] };

        string problem = Assert.Single(SeriesCompletionValidator.Validate(series));

        Assert.Contains("Falta 1 fila", problem, StringComparison.Ordinal);
    }
}
