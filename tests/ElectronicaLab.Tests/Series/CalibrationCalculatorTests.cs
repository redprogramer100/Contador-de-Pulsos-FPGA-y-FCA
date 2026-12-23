using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Tests.Series;

/// <summary>Adaptador de la tabla al motor de FlujoCal: MF, error = (1 − MF)·100, KF corregido y U.</summary>
public sealed class CalibrationCalculatorTests
{
    private static readonly DateTime CalibrationDate = new(2026, 11, 11);
    private readonly BibliotecaInstrumentos _library = BibliotecaInstrumentos.PorDefecto();
    private readonly CalibrationCalculator _calculator = new();

    [Theory]
    [InlineData(CalibrationMethod.VolumeVolume)]
    [InlineData(CalibrationMethod.MassVolume)]
    public void Calculate_CompleteSeries_ErrorIsOneMinusMfTimes100_ForEveryRow(CalibrationMethod method)
    {
        SeriesDocument series = SeriesTestData.Completed(method, rows: 4);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, method, CalibrationDate);

        CalibrationOutcome outcome = _calculator.Calculate(series, inputs, _library);

        Assert.True(outcome.IsValid);
        Assert.Equal(4, outcome.Rows.Count);
        Assert.All(outcome.Rows, row => Assert.Equal((1 - row.MeterFactor) * 100, row.ErrorPercent, 9));
        Assert.All(outcome.Rows, row => Assert.Equal(SeriesTestData.UnderTestKFactor / row.MeterFactor, row.CorrectedKFactor, 9));
        Assert.Equal((1 - outcome.MeterFactor) * 100, outcome.ErrorPercent, 9);
        Assert.True(outcome.ReportedUncertaintyPercent > 0);
        Assert.NotEmpty(outcome.Point.Presupuesto.Fuentes);
    }

    [Fact]
    public void Calculate_Statistics_AreMeanAndSampleDeviationOfRows()
    {
        SeriesDocument series = SeriesTestData.Completed(rows: 4);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);

        CalibrationOutcome outcome = _calculator.Calculate(series, inputs, _library);

        double mean = outcome.Rows.Average(row => row.MeterFactor);
        Assert.Equal(mean, outcome.Statistics.MeanMeterFactor, 12);
        double std = Math.Sqrt(outcome.Rows.Sum(row => Math.Pow(row.MeterFactor - mean, 2)) / 3);
        Assert.Equal(std, outcome.Statistics.StdMeterFactor, 12);
    }

    [Fact]
    public void Calculate_UncertaintyOfError_Is100TimesUncertaintyOfMf()
    {
        SeriesDocument series = SeriesTestData.Completed(rows: 4);
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);

        CalibrationOutcome outcome = _calculator.Calculate(series, inputs, _library);

        Assert.Equal(outcome.MeterFactorUncertainty * 100, outcome.ErrorUncertaintyPercentPoints, 12);
    }

    [Fact]
    public void Calculate_MissingManualData_Throws()
    {
        SeriesDocument complete = SeriesTestData.Completed();
        SeriesDocument series = complete with { Rows = [complete.Rows[0] with { ReferencePressureKilopascal = null }] };
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate);

        Assert.Throws<InvalidOperationException>(() => _calculator.Calculate(series, inputs, _library));
    }

    [Fact]
    public void Calculate_UnknownStandard_Throws()
    {
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate) with { StandardCode = "NO EXISTE" };

        Assert.Throws<InvalidOperationException>(() => _calculator.Calculate(SeriesTestData.Completed(), inputs, _library));
    }

    [Fact]
    public void Calculate_ExpiredStandardAndFewRows_ProducesWarnings()
    {
        // FL PR 03 V venció (certificado de 2023 con 3 años de vigencia) y la serie tiene menos de 4 filas y T < 120 s no aplica.
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(_library, CalibrationMethod.VolumeVolume, CalibrationDate) with { StandardCode = "FL PR 03 V" };

        CalibrationOutcome outcome = _calculator.Calculate(SeriesTestData.Completed(rows: 2), inputs, _library);

        Assert.Contains(outcome.Warnings, warning => warning.Contains("DMIC-LFL-PE-04", StringComparison.Ordinal));
        Assert.Contains(outcome.Warnings, warning => warning.Contains("FL PR 03 V", StringComparison.Ordinal));
    }
}
