using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Cálculo por contador (<see cref="MultiPointCalculation.CalculateAllCounters"/>, el motor sin cambios) y comparación entre
/// contadores con la validación del FPGA (<see cref="CounterComparison"/>).
/// </summary>
public sealed class CounterCalculationAndComparisonTests
{
    private static readonly DateTime CalibrationDate = new(2026, 12, 1);
    private readonly BibliotecaInstrumentos _library = BibliotecaInstrumentos.PorDefecto();
    private readonly CalibrationCalculator _calculator = new();

    // ---------- CalculateAllCounters ----------

    [Fact]
    public void CalculateAllCounters_SingleFca3100_IsTheSameAsCalculateAll()
    {
        // Arrange: regresión con un solo contador (lo de siempre).
        CalibrationDocument calibration = new(
            SeriesTestData.Settings(rows: 3),
            [FlowPointDocument.FromSeriesRows(SeriesTestData.Completed().Rows, true), FlowPointDocument.FromSeriesRows(SeriesTestData.Completed().Rows.Select(row => row with { Number = row.Number }), true)]);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);

        // Act
        IReadOnlyList<CounterCalculation> all = _calculator.CalculateAllCounters(calibration, inputs, _library);
        IReadOnlyList<PointCalculation> legacy = _calculator.CalculateAll(calibration, inputs, _library);

        // Assert
        CounterCalculation single = Assert.Single(all);
        Assert.Equal(CounterKind.Fca3100, single.Counter);
        Assert.Equal(legacy.Select(point => point.Outcome!.MeterFactor), single.Points.Select(point => point.Outcome!.MeterFactor));
        Assert.Equal(legacy.Select(point => point.Outcome!.MeterFactorUncertainty), single.Points.Select(point => point.Outcome!.MeterFactorUncertainty));
        Assert.Equal(legacy.Select(point => point.Label), single.Points.Select(point => point.Label));
    }

    [Fact]
    public void CalculateAllCounters_Both_WithIdenticalReadings_GivesIdenticalResults()
    {
        // Arrange: las dos lecturas de cada fila son iguales → los dos cálculos deben coincidir exactamente.
        CalibrationDocument both = SeriesTestData.Both(points: 2, rows: 3);
        both = both with
        {
            Points = both.Points.Select(point => point with
            {
                Rows = point.Rows.Select(row => row with { Readings = [row.Readings[0], row.Readings[0] with { Counter = CounterKind.Fpga }] }).ToList(),
            }).ToList(),
        };
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);

        // Act
        IReadOnlyList<CounterCalculation> all = _calculator.CalculateAllCounters(both, inputs, _library);

        // Assert
        Assert.Equal([CounterKind.Fca3100, CounterKind.Fpga], all.Select(calculation => calculation.Counter));
        for (int index = 0; index < 2; index++)
        {
            CalibrationOutcome fca = all[0].Points[index].Outcome!;
            CalibrationOutcome fpga = all[1].Points[index].Outcome!;
            Assert.Equal(fca.MeterFactor, fpga.MeterFactor);
            Assert.Equal(fca.MeterFactorUncertainty, fpga.MeterFactorUncertainty);
            Assert.Equal(fca.ErrorPercent, fpga.ErrorPercent);
            Assert.Equal(fca.ErrorUncertaintyPercentPoints, fpga.ErrorUncertaintyPercentPoints);
        }
    }

    [Fact]
    public void CalculateAllCounters_Both_EachCounterUsesOnlyItsCompletedReadings()
    {
        // Arrange: en el punto 1 la fila 3 solo tiene la lectura del FCA3100.
        CalibrationDocument both = SeriesTestData.Both(points: 1, rows: 3);
        PointRow partial = both.Points[0].Rows[2] with { Readings = [both.Points[0].Rows[2].Readings[0], CounterReading.Pending(CounterKind.Fpga)], StartSkewMilliseconds = null };
        both = both with { Points = [both.Points[0] with { Rows = [both.Points[0].Rows[0], both.Points[0].Rows[1], partial] }] };
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);

        // Act
        IReadOnlyList<CounterCalculation> all = _calculator.CalculateAllCounters(both, inputs, _library);

        // Assert
        Assert.Equal(3, all[0].Points[0].Outcome!.Rows.Count);
        Assert.Equal(2, all[1].Points[0].Outcome!.Rows.Count);
    }

    // ---------- CounterComparison ----------

    [Fact]
    public void Build_SimultaneousRows_DifferencesInPulsesFrequencyMfAndError()
    {
        // Arrange: FPGA +3 pulsos sobre 30 000 → +0,01 %; frecuencia FPGA 16 ppm por debajo.
        PointRow row = new(
            1,
            [
                SeriesTestData.Reading(CounterKind.Fca3100, 30_000, 30_090) with { ReferenceFrequencyHz = 250, UnderTestFrequencyHz = 250.75 },
                SeriesTestData.Reading(CounterKind.Fpga, 30_003, 30_093) with { ReferenceFrequencyHz = 250 * (1 - 16e-6), UnderTestFrequencyHz = 250.75 * (1 - 16e-6) },
            ],
            20, 20, 250, 240, 2.5);
        CalibrationDocument calibration = new(SeriesTestData.Settings(rows: 1), [new FlowPointDocument([row], true)]) { Counters = CounterSelection.Both };

        // Act
        CounterComparisonReport report = CounterComparison.Build(calibration, []);

        // Assert
        CounterRowDifference difference = Assert.Single(Assert.Single(report.Points).Rows);
        Assert.Equal(0.01, difference.ReferencePulsesDifferencePercent!.Value, 9);
        Assert.Equal(3.0 / 30_090 * 100, difference.UnderTestPulsesDifferencePercent!.Value, 9);
        Assert.Equal(-16, difference.ReferenceFrequencyPpm!.Value, 6);
        Assert.Equal(-16, difference.UnderTestFrequencyPpm!.Value, 6);
        Assert.Equal(2.5, difference.StartSkewMilliseconds);
        Assert.True(report.Validation.WithinTolerance);
        Assert.Equal(-16.0, report.Validation.SuggestedCorrectionPpm);
    }

    [Fact]
    public void Build_NonSimultaneousRow_IsExcludedAndCounted()
    {
        // Arrange
        CalibrationDocument both = SeriesTestData.Both(points: 1, rows: 3);
        PointRow repeated = both.Points[0].Rows[1] with { StartSkewMilliseconds = null };
        both = both with { Points = [both.Points[0] with { Rows = [both.Points[0].Rows[0], repeated, both.Points[0].Rows[2]] }] };

        // Act
        CounterComparisonReport report = CounterComparison.Build(both, []);

        // Assert
        CounterPointComparison point = Assert.Single(report.Points);
        Assert.Equal([1, 3], point.Rows.Select(row => row.RowNumber));
        Assert.Equal(1, point.NonSimultaneousRows);
    }

    [Fact]
    public void Build_WithCalculations_ComparesMfAndErrorPerPoint()
    {
        // Arrange
        CalibrationDocument both = SeriesTestData.Both(points: 2, rows: 3);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);
        IReadOnlyList<CounterCalculation> calculations = _calculator.CalculateAllCounters(both, inputs, _library);

        // Act
        CounterComparisonReport report = CounterComparison.Build(both, calculations);

        // Assert
        Assert.Equal(2, report.Points.Count);
        for (int index = 0; index < 2; index++)
        {
            Assert.Equal(calculations[0].Points[index].Outcome!.MeterFactor, report.Points[index].MeterFactorFca);
            Assert.Equal(calculations[1].Points[index].Outcome!.MeterFactor, report.Points[index].MeterFactorFpga);
            Assert.Equal(calculations[1].Points[index].Outcome!.ErrorPercent, report.Points[index].ErrorPercentFpga);
        }
    }

    [Theory]
    [InlineData(40, 50, true)]
    [InlineData(-49.9, 50, true)]
    [InlineData(60, 50, false)]
    [InlineData(60, 100, true)]
    public void Build_Tolerance_DecidesTheVerdict(double fpgaPpm, double tolerance, bool expected)
    {
        // Arrange
        PointRow row = new(
            1,
            [
                SeriesTestData.Reading(CounterKind.Fca3100, 30_000, 30_090) with { ReferenceFrequencyHz = 250, UnderTestFrequencyHz = 250 },
                SeriesTestData.Reading(CounterKind.Fpga, 30_000, 30_090) with { ReferenceFrequencyHz = 250 * (1 + (fpgaPpm * 1e-6)), UnderTestFrequencyHz = 250 * (1 + (fpgaPpm * 1e-6)) },
            ],
            20, 20, 250, 240, 1);
        CalibrationDocument calibration = new(SeriesTestData.Settings(rows: 1), [new FlowPointDocument([row], true)]) { Counters = CounterSelection.Both };

        // Act
        CounterComparisonReport report = CounterComparison.Build(calibration, [], tolerance);

        // Assert
        Assert.Equal(expected, report.Validation.WithinTolerance);
        Assert.Equal(tolerance, report.Validation.TolerancePpm);
    }

    [Fact]
    public void Build_SuggestedCorrection_AddsTheAppliedFactor()
    {
        // Arrange: ya se mide con −10 ppm y aún queda −6 ppm de diferencia → sugerido −16 ppm.
        PointRow row = new(
            1,
            [
                SeriesTestData.Reading(CounterKind.Fca3100, 30_000, 30_090) with { ReferenceFrequencyHz = 250, UnderTestFrequencyHz = 250 },
                SeriesTestData.Reading(CounterKind.Fpga, 30_000, 30_090, ppm: -10) with { ReferenceFrequencyHz = 250 * (1 - 6e-6), UnderTestFrequencyHz = 250 * (1 - 6e-6) },
            ],
            20, 20, 250, 240, 1);
        CalibrationDocument calibration = new(SeriesTestData.Settings(rows: 1), [new FlowPointDocument([row], true)]) { Counters = CounterSelection.Both };

        // Act
        CounterComparisonReport report = CounterComparison.Build(calibration, []);

        // Assert
        Assert.Equal(-16.0, report.Validation.SuggestedCorrectionPpm);
    }

    [Fact]
    public void Build_NoSimultaneousRows_NoVerdictAndNoSuggestion()
    {
        // Arrange
        CalibrationDocument both = SeriesTestData.Both(points: 1, rows: 2);
        both = both with { Points = [both.Points[0] with { Rows = [.. both.Points[0].Rows.Select(row => row with { StartSkewMilliseconds = null })] }] };

        // Act
        CounterComparisonReport report = CounterComparison.Build(both, []);

        // Assert
        Assert.Null(report.Validation.WithinTolerance);
        Assert.Null(report.Validation.SuggestedCorrectionPpm);
        Assert.Equal(0, report.Validation.ReferenceFrequencyPpm.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(double.NaN)]
    public void Build_InvalidTolerance_Throws(double tolerance) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => CounterComparison.Build(SeriesTestData.Both(1, 1), [], tolerance));

    [Fact]
    public void Statistic_UsesTheSampleStandardDeviation()
    {
        ValidationStatistic statistic = CounterComparison.Statistic([1, 2, 3, null, double.NaN]);

        Assert.Equal(3, statistic.Count);
        Assert.Equal(2, statistic.Mean);
        Assert.Equal(1, statistic.StandardDeviation!.Value, 12);
    }
}
