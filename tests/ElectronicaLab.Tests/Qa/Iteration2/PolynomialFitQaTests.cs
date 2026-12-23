using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Modelo;
using ElectronicaLab.Desktop.Services;
using ElectronicaLab.Desktop.ViewModels.Instruments;
using ElectronicaLab.Tests.TestDoubles;

namespace ElectronicaLab.Tests.Qa.Iteration2;

/// <summary>
/// QA iteración 2 (exactitud: sin hallazgo; QA2-009, QA2-010): exactitud del ajuste cúbico MFp(Q) con caudales altos y rangos estrechos, y el
/// mensaje que ve el usuario cuando no se puede ajustar.
/// </summary>
public sealed class PolynomialFitQaTests : IDisposable
{
    // Polinomio del electromagnético FL PR 02 de la planilla (INFORME-ECUACIONES §5), Q en L/min.
    private static readonly double[] _flPr02 = [0.9949296817534797, -3.23465e-06, 2.41214e-09, -6.20722e-13];

    private readonly CultureInfo _previousCulture = CultureInfo.CurrentCulture;

    public PolynomialFitQaTests() => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("es-BO");

    public void Dispose() => CultureInfo.CurrentCulture = _previousCulture;

    [Fact]
    public void FitPolynomial_WithThreeDistinctFlows_ShowsMessageWithoutTechnicalParameterName()
    {
        // Arrange: un patrón con solo 3 caudales distintos (la cúbica necesita 4).
        StandardEditorViewModel editor = NewEditor(("100", "0,9990"), ("800", "0,9985"), ("1600", "0,9980"));

        // Act
        editor.FitPolynomialCommand.Execute(null);

        // Assert: el mensaje se entiende y no arrastra el sufijo técnico de ArgumentException.
        Assert.NotNull(editor.FitErrorText);
        Assert.Contains("4 caudales distintos", editor.FitErrorText, StringComparison.Ordinal);
        Assert.DoesNotContain("(Parameter", editor.FitErrorText, StringComparison.Ordinal);
    }

    [Fact]
    public void Fit_CertificateUpTo1600LitersPerMinute_RecoversThePlanillaCubic()
    {
        // Arrange: puntos exactos sobre el polinomio de la planilla, de 100 a 1600 L/min.
        double[] flows = [100, 300, 500, 700, 900, 1100, 1300, 1600];
        List<double> factors = flows.Select(flow => PolynomialLeastSquares.Evaluate(_flPr02, flow)).ToList();

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(flows, factors);

        // Assert
        for (int index = 0; index < _flPr02.Length; index++)
        {
            double relative = Math.Abs(fit.Coefficients[index] - _flPr02[index]) / Math.Abs(_flPr02[index]);
            Assert.True(relative < 1e-8, $"b{index}: error relativo {relative:E2}");
        }

        Assert.All(fit.Residuals, residual => Assert.True(Math.Abs(residual.Residual) < 1e-14, $"residual {residual.Residual:E2}"));
    }

    [Theory]
    [InlineData(1500.0, 20.0)] // rango 1500–1600 L/min
    [InlineData(1590.0, 2.0)] // rango 1590–1600 L/min (mal condicionado: (x̄/s)³ ≈ 3·10⁷)
    public void Fit_NarrowHighFlowRange_FittedValuesMatchAnExactDecimalReference(double first, double step)
    {
        // Arrange: 6 caudales en un rango estrecho y MF con ruido de ±1·10⁻⁵ (típico de un certificado).
        double[] noise = [1e-5, -1e-5, 0.5e-5, -0.5e-5, 1e-5, -1e-5];
        double[] flows = Enumerable.Range(0, 6).Select(index => first + (index * step)).ToArray();
        double[] factors = flows.Select((flow, index) => PolynomialLeastSquares.Evaluate(_flPr02, flow) + noise[index]).ToArray();

        // Act
        PolynomialFitResult fit = PolynomialLeastSquares.Fit(flows, factors);
        double[] reference = DecimalLeastSquaresFitted(flows, factors);

        // Assert: el valor ajustado que se muestra (y el que usará el motor con b0..b3) coincide con la referencia exacta.
        double worst = fit.Residuals.Select((residual, index) => Math.Abs(residual.Fitted - reference[index])).Max();
        Assert.True(worst < 1e-9, $"Diferencia máxima con la referencia: {worst:E2}");

        // Los coeficientes copiados al editor como texto («R») y vueltos a leer dan el mismo MFp(Q).
        var standard = new PatronFlujo { Coeficientes = [.. fit.Coefficients.Select(value => double.Parse(value.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture))] };
        Assert.All(flows.Select((flow, index) => Math.Abs(standard.FactorMedidor(flow) - reference[index])), difference => Assert.True(difference < 1e-9, $"{difference:E2}"));
    }

    [Fact]
    public void Fit_AlmostRepeatedFlows_IsRejectedWithAClearMessage()
    {
        // Arrange: cuatro caudales «distintos» que solo difieren en la 13.ª cifra.
        double[] flows = [1600, 1600 + 1e-9, 1600 + 2e-9, 1600 + 3e-9];
        double[] factors = [0.995, 0.995, 0.995, 0.995];

        // Act
        ArgumentException error = Assert.ThrowsAny<ArgumentException>(() => PolynomialLeastSquares.Fit(flows, factors));

        // Assert
        Assert.Contains("demasiado próximos", error.Message, StringComparison.Ordinal);
    }

    private static StandardEditorViewModel NewEditor(params (string Flow, string Factor)[] points)
    {
        var standard = new PatronFlujo
        {
            Codigo = "QA 01",
            FechaCalibracion = new DateTime(2026, 1, 10),
            VigenciaAnios = 1,
            PuntosCertificado = [.. points.Select(point => new PuntoCertificadoPatron(
                double.Parse(point.Flow, CultureInfo.GetCultureInfo("es-BO")),
                double.Parse(point.Factor, CultureInfo.GetCultureInfo("es-BO"))))],
        };
        return new StandardEditorViewModel(standard, isNew: false, Substitute.For<IDialogService>(), new ManualTimeProvider(new DateTimeOffset(2026, 11, 12, 15, 0, 0, TimeSpan.Zero)));
    }

    /// <summary>
    /// Valores ajustados exactos de referencia: ecuaciones normales en la variable centrada y escalada z ∈ [−1, 1]
    /// (bien condicionadas) resueltas con <see cref="decimal"/> (28 cifras).
    /// </summary>
    private static double[] DecimalLeastSquaresFitted(double[] x, double[] y)
    {
        const int p = 4;
        decimal center = x.Select(value => (decimal)value).Average();
        decimal scale = x.Select(value => Math.Abs((decimal)value - center)).Max();
        decimal[][] rows = x.Select(value =>
        {
            decimal z = ((decimal)value - center) / scale;
            return new[] { 1m, z, z * z, z * z * z };
        }).ToArray();
        var a = new decimal[p, p + 1];
        for (int i = 0; i < p; i++)
        {
            for (int j = 0; j < p; j++)
            {
                a[i, j] = rows.Sum(row => row[i] * row[j]);
            }

            a[i, p] = rows.Select((row, index) => row[i] * (decimal)y[index]).Sum();
        }

        for (int k = 0; k < p; k++)
        {
            for (int i = k + 1; i < p; i++)
            {
                decimal factor = a[i, k] / a[k, k];
                for (int j = k; j <= p; j++)
                {
                    a[i, j] -= factor * a[k, j];
                }
            }
        }

        var c = new decimal[p];
        for (int i = p - 1; i >= 0; i--)
        {
            decimal sum = a[i, p];
            for (int j = i + 1; j < p; j++)
            {
                sum -= a[i, j] * c[j];
            }

            c[i] = sum / a[i, i];
        }

        return rows.Select(row => (double)((c[0] * row[0]) + (c[1] * row[1]) + (c[2] * row[2]) + (c[3] * row[3]))).ToArray();
    }
}
