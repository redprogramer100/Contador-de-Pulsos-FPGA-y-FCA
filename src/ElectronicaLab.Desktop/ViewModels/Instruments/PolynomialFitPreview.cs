using System.Globalization;
using ElectronicaLab.Application.InstrumentLibrary;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>Coeficiente del polinomio para mostrar.</summary>
/// <param name="Name">«b0», «b1»…</param>
/// <param name="Value">Valor.</param>
/// <param name="Text">Valor con todas sus cifras (cultura actual).</param>
public sealed record FitCoefficient(string Name, double Value, string Text);

/// <summary>
/// Resultado del ajuste MFp(Q) mostrado al usuario ANTES de aplicarlo: coeficientes, residual de cada punto, desviación
/// residual y R². Los coeficientes del patrón solo cambian si el usuario confirma «Aplicar coeficientes».
/// </summary>
public sealed class PolynomialFitPreview
{
    /// <summary>Crea la vista previa.</summary>
    /// <param name="result">Ajuste.</param>
    public PolynomialFitPreview(PolynomialFitResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        Result = result;
        Coefficients = result.Coefficients
            .Select((value, index) => new FitCoefficient(string.Create(CultureInfo.InvariantCulture, $"b{index}"), value, EditorNumber.Format(value)))
            .ToList();
    }

    /// <summary>Ajuste completo.</summary>
    public PolynomialFitResult Result { get; }

    /// <summary>Coeficientes b0..b3.</summary>
    public IReadOnlyList<FitCoefficient> Coefficients { get; }

    /// <summary>Residual de cada punto (caudal, MF del certificado, MF del polinomio, diferencia), ordenados por caudal.</summary>
    public IReadOnlyList<PolynomialFitResidual> Residuals => Result.Residuals;

    /// <summary>R² con 8 decimales.</summary>
    public string RSquaredText => Result.RSquared.ToString("0.00000000", CultureInfo.CurrentCulture);

    /// <summary>Desviación estándar residual, o la explicación de por qué no hay.</summary>
    public string ResidualStandardDeviationText => Result.ResidualStandardDeviation is { } deviation
        ? deviation.ToString("G6", CultureInfo.CurrentCulture)
        : "— (con 4 puntos el polinomio pasa por todos: no quedan grados de libertad)";

    /// <summary>Residual de mayor valor absoluto.</summary>
    public double MaxAbsoluteResidual => Result.Residuals.Max(residual => Math.Abs(residual.Residual));

    /// <summary>Resumen en una línea.</summary>
    public string Summary => string.Create(
        CultureInfo.CurrentCulture,
        $"Ajuste cúbico con {Result.PointCount} puntos: R² = {RSquaredText}; desviación residual s = {ResidualStandardDeviationText}; residual máximo {MaxAbsoluteResidual:G4}.");
}
