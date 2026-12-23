using ElectronicaLab.Application.Series;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Calibration.Persistencia;

namespace ElectronicaLab.Tests.Series;

/// <summary>
/// Caudal con el que se evalúa MFp(Q) (dato nuevo del patrón: el del patrón o el del IBP) y densidad del patrón como dato
/// único de la serie (planilla 'Protocol RP'!G21, sin promediar).
/// </summary>
public sealed class MeterFactorFlowAndDensityTests
{
    private const double ReferenceKFactor = 100;
    private const double UnderTestKFactor = 50;
    private const string StandardCode = "FL PR 02";
    private static readonly DateTime CalibrationDate = new(2026, 11, 11);
    private readonly CalibrationCalculator _calculator = new();

    [Fact]
    public void MeterFactorFlow_ChoosesTheFlowOfTheStandardOrOfTheMeterUnderTest()
    {
        // Arrange
        RowComputation row = RowCalculator.Compute(30_000, 30_000, 120, ReferenceKFactor, UnderTestKFactor);
        var standard = new PatronFlujo();

        // Act
        double byStandard = CalibrationCalculator.MeterFactorFlow(standard, row);
        standard.CaudalEvaluacion = CaudalEvaluacionMF.CaudalIbp;
        double byMeterUnderTest = CalibrationCalculator.MeterFactorFlow(standard, row);

        // Assert
        Assert.Equal(150, byStandard, 9);
        Assert.Equal(300, byMeterUnderTest, 9);
    }

    [Theory]
    [InlineData(CaudalEvaluacionMF.CaudalPatron)]
    [InlineData(CaudalEvaluacionMF.CaudalIbp)]
    public void Calculate_MeterFactorIsProportionalToMfpEvaluatedAtTheChosenFlow(CaudalEvaluacionMF source)
    {
        // Arrange: MFp(Q) = 1 + 10⁻⁴·Q con caudales del patrón (~150 L/min) y del IBP (~300 L/min) muy distintos.
        SeriesDocument series = Series(CalibrationMethod.VolumeVolume);
        (BibliotecaInstrumentos flat, CalibrationInputs inputs) = LibraryWith([1.0, 0, 0, 0], CaudalEvaluacionMF.CaudalPatron);
        (BibliotecaInstrumentos sloped, _) = LibraryWith([1.0, 1e-4, 0, 0], source);
        double flow = series.CompletedRows.Average(row => source == CaudalEvaluacionMF.CaudalIbp
            ? row.Computed!.UnderTestFlowLitersPerMinute
            : row.Computed!.ReferenceFlowPerMinute);

        // Act
        CalibrationOutcome withoutMfp = _calculator.Calculate(series, inputs, flat);
        CalibrationOutcome withMfp = _calculator.Calculate(series, inputs, sloped);

        // Assert
        Assert.Equal(1 + (1e-4 * flow), withMfp.MeterFactor / withoutMfp.MeterFactor, 12);
    }

    [Fact]
    public void Calculate_FlowSourceChangesTheResult()
    {
        SeriesDocument series = Series(CalibrationMethod.VolumeVolume);
        (BibliotecaInstrumentos byStandard, CalibrationInputs inputs) = LibraryWith([1.0, 1e-4, 0, 0], CaudalEvaluacionMF.CaudalPatron);
        (BibliotecaInstrumentos byMeter, _) = LibraryWith([1.0, 1e-4, 0, 0], CaudalEvaluacionMF.CaudalIbp);

        double mfByStandard = _calculator.Calculate(series, inputs, byStandard).MeterFactor;
        double mfByMeter = _calculator.Calculate(series, inputs, byMeter).MeterFactor;

        Assert.True(mfByMeter > mfByStandard);
    }

    [Fact]
    public void Calculate_MassVolume_UsesTheSingleSeriesDensityAsIs()
    {
        // Arrange
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 4) with { ReferenceDensity = 997.123 };
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, CalibrationMethod.MassVolume, CalibrationDate);

        // Act
        CalibrationOutcome outcome = _calculator.Calculate(series, inputs, library);

        // Assert
        Assert.Equal(997.123, outcome.StandardDensityUsed);
    }

    [Fact]
    public void Calculate_VolumeVolume_IgnoresDensity()
    {
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.VolumeVolume, rows: 4) with { ReferenceDensity = 997.123 };
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, CalibrationMethod.VolumeVolume, CalibrationDate);

        CalibrationOutcome outcome = _calculator.Calculate(series, inputs, library);

        Assert.Null(outcome.StandardDensityUsed);
    }

    [Fact]
    public void Calculate_MassVolumeWithoutDensity_Throws()
    {
        SeriesDocument series = SeriesTestData.Completed(CalibrationMethod.MassVolume, rows: 4) with { ReferenceDensity = null };
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, CalibrationMethod.MassVolume, CalibrationDate);

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => _calculator.Calculate(series, inputs, library));

        Assert.Contains("densidad del patrón", error.Message, StringComparison.Ordinal);
    }

    private static SeriesDocument Series(CalibrationMethod method)
    {
        var settings = new SeriesSettings(method, ReferenceKFactor, UnderTestKFactor, SeriesTestData.GateSeconds, 4);
        List<SeriesRow> rows = Enumerable.Range(1, 4).Select(number =>
        {
            long reference = 30_000 + (number * 7);
            long underTest = 30_090 + (number * 11);
            RowComputation computed = RowCalculator.Compute(reference, underTest, SeriesTestData.GateSeconds, ReferenceKFactor, UnderTestKFactor);
            return new SeriesRow(number, SeriesRowStatus.Completed, reference, underTest, SeriesTestData.GateSeconds, 250, 250.75, computed, 20.0, 20.1, 250, 240, null);
        }).ToList();
        return new SeriesDocument(settings, rows, IsFinished: true);
    }

    private static (BibliotecaInstrumentos Library, CalibrationInputs Inputs) LibraryWith(double[] coefficients, CaudalEvaluacionMF source)
    {
        BibliotecaInstrumentos library = BibliotecaInstrumentos.PorDefecto();
        PatronFlujo standard = library.BuscarPatron(StandardCode)!;
        standard.Coeficientes = coefficients;
        standard.CaudalEvaluacion = source;
        CalibrationInputs inputs = CalibrationInputs.DefaultsFor(library, CalibrationMethod.VolumeVolume, CalibrationDate) with { StandardCode = StandardCode };
        return (library, inputs);
    }
}
