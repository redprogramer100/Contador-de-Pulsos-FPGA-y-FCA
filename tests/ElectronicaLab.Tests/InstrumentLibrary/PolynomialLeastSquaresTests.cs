using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Tests.InstrumentLibrary;

/// <summary>Ajuste cúbico MFp(Q) por mínimos cuadrados hecho en la aplicación (QR de Householder con Q centrado y escalado).</summary>
public sealed class PolynomialLeastSquaresTests
{
    // Polinomio del Coriolis FL PR 03 (modo masa) de la planilla (INFORME-ECUACIONES §5), Q en kg/min (165–3009).
    private static readonly double[] KnownCoefficients = [0.999158606259892, -4.85561906971104e-07, 4.07331847558873e-10, -9.01887014822592e-14];

    private static readonly double[] CertificateFlows = [165, 300, 500, 800, 1100, 1500, 1900, 2300, 2700, 3009];

    [Fact]
    public void Fit_PointsOnAKnownCubic_ReproducesItsCoefficients()
    {
        // Arrange
        List<double> factors = CertificateFlows.Select(flow => PolynomialLeastSquares.Evaluate(KnownCoefficients, flow)).ToList();

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(CertificateFlows, factors);

        // Assert
        Assert.Equal(4, fit.Coefficients.Count);
        for (int index = 0; index < KnownCoefficients.Length; index++)
        {
            double relativeError = Math.Abs(fit.Coefficients[index] - KnownCoefficients[index]) / Math.Abs(KnownCoefficients[index]);
            Assert.True(relativeError < 1e-7, $"b{index}: {fit.Coefficients[index]:R} frente a {KnownCoefficients[index]:R} (error relativo {relativeError:E2}).");
        }

        Assert.All(fit.Residuals, residual => Assert.True(Math.Abs(residual.Residual) < 1e-14, $"residual {residual.Residual:E2}"));
        Assert.Equal(1.0, fit.RSquared, 12);
        Assert.True(fit.ResidualStandardDeviation < 1e-14);
    }

    [Fact]
    public void Fit_KnownCubic_EvaluatesLikeThePatronFlujoOfTheEngine()
    {
        // Arrange
        List<double> factors = CertificateFlows.Select(flow => PolynomialLeastSquares.Evaluate(KnownCoefficients, flow)).ToList();
        var standard = new PatronFlujo { Coeficientes = KnownCoefficients };

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(CertificateFlows, factors);
        var fitted = new PatronFlujo { Coeficientes = [.. fit.Coefficients] };

        // Assert: el motor da el mismo MFp(Q) en todo el intervalo con los coeficientes ajustados.
        foreach (double flow in new[] { 165.0, 1234.5, 3009.0 })
        {
            Assert.Equal(standard.FactorMedidor(flow), fitted.FactorMedidor(flow), 14);
        }
    }

    [Fact]
    public void Fit_NoisyPoints_ReportsResidualsDeviationAndRSquared()
    {
        // Arrange: ruido determinista de ±2·10⁻⁵ sobre la cúbica conocida.
        double[] noise = [2e-5, -1e-5, 0, 1.5e-5, -2e-5, 1e-5, -0.5e-5, 2e-5, -1.5e-5, 0.5e-5];
        List<double> factors = CertificateFlows.Select((flow, index) => PolynomialLeastSquares.Evaluate(KnownCoefficients, flow) + noise[index]).ToList();

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(CertificateFlows, factors);

        // Assert
        Assert.Equal(CertificateFlows.Length, fit.PointCount);
        Assert.All(fit.Residuals, residual => Assert.Equal(residual.Y - fit.Evaluate(residual.X), residual.Residual, 15));
        double residualSquares = fit.Residuals.Sum(residual => residual.Residual * residual.Residual);
        Assert.Equal(Math.Sqrt(residualSquares / (CertificateFlows.Length - 4)), fit.ResidualStandardDeviation!.Value, 15);
        double mean = factors.Average();
        double totalSquares = factors.Sum(value => (value - mean) * (value - mean));
        Assert.Equal(1 - (residualSquares / totalSquares), fit.RSquared, 12);
        Assert.InRange(fit.RSquared, 0, 1);

        // Mínimos cuadrados: los residuales son ortogonales a 1, Q, Q² y Q³ (relativo a la escala de cada columna).
        Assert.True(Math.Abs(fit.Residuals.Sum(residual => residual.Residual)) < 1e-12);
    }

    [Fact]
    public void Fit_ExactlyFourDistinctPoints_InterpolatesAndHasNoResidualDeviation()
    {
        // Arrange
        double[] flows = [200, 900, 1800, 2900];
        List<double> factors = flows.Select(flow => PolynomialLeastSquares.Evaluate(KnownCoefficients, flow) + 1e-5).ToList();

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(flows, factors);

        // Assert
        Assert.Null(fit.ResidualStandardDeviation);
        Assert.All(fit.Residuals, residual => Assert.True(Math.Abs(residual.Residual) < 1e-12));
    }

    [Fact]
    public void Fit_RepeatedFlowsWithEnoughDistinctOnes_AveragesTheRepeatedPoint()
    {
        // Arrange: Q = 1000 repetido con MF distintos; hay 5 caudales distintos.
        double[] flows = [200, 600, 1000, 1000, 1800, 2900];
        List<double> factors = flows.Select(flow => PolynomialLeastSquares.Evaluate(KnownCoefficients, flow)).ToList();
        factors[2] += 1e-4;
        factors[3] -= 1e-4;

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(flows, factors);

        // Assert: los dos puntos repetidos quedan a ambos lados del polinomio.
        Assert.True(fit.Residuals[2].Residual > 0);
        Assert.True(fit.Residuals[3].Residual < 0);
        Assert.NotNull(fit.ResidualStandardDeviation);
    }

    [Fact]
    public void Fit_OnlyThreeDistinctFlows_ThrowsClearMessageInsteadOfReducingTheDegree()
    {
        // Arrange: 5 puntos pero solo 3 caudales distintos.
        double[] flows = [500, 500, 1500, 1500, 2500];
        double[] factors = [0.999, 0.9991, 0.9985, 0.9986, 0.998];

        // Act
        ArgumentException error = Assert.Throws<PolynomialFitException>(() => PolynomialLeastSquares.Fit(flows, factors));

        // Assert
        Assert.Contains("al menos 4 caudales distintos; hay 3", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void Fit_FewerPointsThanCoefficients_Throws(int count)
    {
        double[] flows = [.. CertificateFlows.Take(count)];
        double[] factors = [.. flows.Select(_ => 0.999)];

        Assert.Throws<PolynomialFitException>(() => PolynomialLeastSquares.Fit(flows, factors));
    }

    [Fact]
    public void Fit_AlmostRepeatedFlows_AreRejectedAsIllConditioned()
    {
        // Arrange: 4 caudales «distintos» pero dos separados por 10⁻¹² kg/min.
        double[] flows = [500, 1500, 2500, 2500 + 1e-12];
        double[] factors = [0.999, 0.9985, 0.998, 0.9981];

        // Act / Assert
        ArgumentException error = Assert.Throws<PolynomialFitException>(() => PolynomialLeastSquares.Fit(flows, factors));
        Assert.Contains("demasiado próximos", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Fit_DifferentLengthsOrNotFinite_Throws()
    {
        Assert.Throws<PolynomialFitException>(() => PolynomialLeastSquares.Fit([1, 2, 3, 4], [1, 2, 3]));
        Assert.Throws<PolynomialFitException>(() => PolynomialLeastSquares.Fit([1, 2, 3, double.NaN], [1, 2, 3, 4]));
        Assert.Throws<PolynomialFitException>(() => PolynomialLeastSquares.Fit([1, 2, 3, 4], [1, 2, double.PositiveInfinity, 4]));
    }

    [Fact]
    public void Fit_DegreeOne_MatchesTheEngineStraightLine()
    {
        // Arrange
        double[] x = [13.96, 15.98, 18.00, 20.03, 22.02, 24.06];
        double[] y = [14.0, 16.0, 18.0, 20.0, 22.0, 24.0];
        RectaAjuste line = RectaAjuste.Ajustar(x, y);

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(x, y, degree: 1);

        // Assert
        Assert.Equal(line.Interseccion, fit.Coefficients[0], 10);
        Assert.Equal(line.Pendiente, fit.Coefficients[1], 12);
    }

    [Fact]
    public void Fit_ConstantFactors_GivesRSquaredOneAndFlatPolynomial()
    {
        double[] factors = [.. CertificateFlows.Select(_ => 0.9995)];

        PolynomialFitResult fit = PolynomialLeastSquares.Fit(CertificateFlows, factors);

        Assert.Equal(1.0, fit.RSquared);
        Assert.Equal(0.9995, fit.Evaluate(1234), 12);
    }
}
