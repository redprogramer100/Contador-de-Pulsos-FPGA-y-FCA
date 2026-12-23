using System.Globalization;

namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>Residual de un punto del ajuste.</summary>
/// <param name="X">Abscisa (caudal).</param>
/// <param name="Y">Valor medido (MF del certificado).</param>
/// <param name="Fitted">Valor del polinomio ajustado en <paramref name="X"/>.</param>
/// <param name="Residual">Y − valor ajustado.</param>
public sealed record PolynomialFitResidual(double X, double Y, double Fitted, double Residual);

/// <summary>Resultado de un ajuste polinómico por mínimos cuadrados.</summary>
/// <param name="Coefficients">Coeficientes b0..bd en potencias crecientes de x (b0 + b1·x + … + bd·x^d).</param>
/// <param name="Residuals">Residual de cada punto, en el orden de entrada.</param>
/// <param name="ResidualStandardDeviation">
/// Desviación estándar residual s = √(Σr²/(n − p)), con p = grado + 1; <c>null</c> si n = p (el polinomio pasa por todos
/// los puntos y no quedan grados de libertad).
/// </param>
/// <param name="RSquared">Coeficiente de determinación R² = 1 − Σr²/Σ(y − ȳ)² (1 si todos los y son iguales).</param>
/// <param name="Degree">Grado del polinomio.</param>
public sealed record PolynomialFitResult(
    IReadOnlyList<double> Coefficients,
    IReadOnlyList<PolynomialFitResidual> Residuals,
    double? ResidualStandardDeviation,
    double RSquared,
    int Degree)
{
    /// <summary>Número de puntos ajustados.</summary>
    public int PointCount => Residuals.Count;

    /// <summary>Evalúa el polinomio ajustado (Horner).</summary>
    /// <param name="x">Abscisa.</param>
    /// <returns>Valor.</returns>
    public double Evaluate(double x) => PolynomialLeastSquares.Evaluate(Coefficients, x);
}

/// <summary>
/// No se puede ajustar el polinomio con esos puntos. <see cref="Exception.Message"/> está escrito para el usuario y no
/// lleva el sufijo técnico «(Parameter '…')» de <see cref="ArgumentException"/> (QA2-009).
/// </summary>
public sealed class PolynomialFitException : ArgumentException
{
    /// <summary>Crea la excepción con un mensaje genérico.</summary>
    public PolynomialFitException()
        : base("No se pudo ajustar el polinomio con estos puntos.")
    {
    }

    /// <summary>Crea la excepción.</summary>
    /// <param name="message">Mensaje para el usuario.</param>
    public PolynomialFitException(string message)
        : base(message)
    {
    }

    /// <summary>Crea la excepción con la causa.</summary>
    /// <param name="message">Mensaje para el usuario.</param>
    /// <param name="innerException">Causa.</param>
    public PolynomialFitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Ajuste polinómico por mínimos cuadrados ordinarios, hecho íntegramente en la aplicación (sin bibliotecas externas).
/// Se usa para obtener el polinomio cúbico MFp(Q) = b0 + b1·Q + b2·Q² + b3·Q³ de un patrón a partir de los puntos de su
/// certificado (INFORME-ECUACIONES §5).
/// </summary>
/// <remarks>
/// <para>
/// Método numéricamente estable: la abscisa se centra y escala, z = (x − x̄)/s con s = máx |x − x̄|, de modo que z ∈ [−1, 1]
/// (sin esto, con Q ≈ 3000 kg/min la columna Q³ ≈ 3·10¹⁰ arruina el condicionamiento); el sistema sobredeterminado
/// V·c = y en z se resuelve con factorización QR de Householder (sin formar las ecuaciones normales VᵀV, que elevan al
/// cuadrado el número de condición); y los coeficientes en z se pasan a potencias de x con el binomio de Newton.
/// </para>
/// <para>
/// Decisión con pocos puntos: NO se reduce el grado en silencio. Si hay menos abscisas distintas que coeficientes
/// (grado + 1; 4 para la cúbica) se lanza un error claro, porque la planilla define MFp como cúbica y un polinomio de otro
/// grado cambiaría el modelo sin que el usuario lo note. Con exactamente 4 puntos distintos la cúbica interpola los puntos
/// (residuales nulos) y la desviación residual queda sin definir (<c>null</c>).
/// </para>
/// <para>Todos los puntos pesan lo mismo (como LINEST de Excel): la incertidumbre de cada punto no pondera el ajuste.</para>
/// </remarks>
public static class PolynomialLeastSquares
{
    /// <summary>Grado del polinomio MFp(Q) de la planilla.</summary>
    public const int CubicDegree = 3;

    /// <summary>Grado máximo admitido.</summary>
    public const int MaxDegree = 6;

    // Un pivote de R menor que esta fracción del mayor indica columnas linealmente dependientes (abscisas casi repetidas).
    private const double RankTolerance = 1e-12;

    private const string TooCloseMessage =
        "Los caudales de los puntos están demasiado próximos entre sí para ajustar el polinomio (difieren menos de una millonésima del caudal mayor). Revisa los puntos del certificado.";

    /// <summary>Ajusta un polinomio de grado <paramref name="degree"/> a los puntos (x, y).</summary>
    /// <param name="x">Abscisas (caudales).</param>
    /// <param name="y">Ordenadas (MF).</param>
    /// <param name="degree">Grado (por defecto 3).</param>
    /// <returns>Coeficientes, residuales, desviación residual y R².</returns>
    /// <exception cref="ArgumentNullException">Si alguna lista es <c>null</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Si el grado no está entre 0 y <see cref="MaxDegree"/>.</exception>
    /// <exception cref="PolynomialFitException">
    /// Si las listas no tienen la misma longitud, algún valor no es finito, hay menos abscisas distintas que coeficientes o
    /// las abscisas están tan próximas que el ajuste no es fiable (menos de <see cref="AbscissaTolerance.RelativeTolerance"/>
    /// relativo entre sí). El mensaje está escrito para el usuario.
    /// </exception>
    /// <example>
    /// <code>
    /// PolynomialFitResult fit = PolynomialLeastSquares.Fit(caudales, factores);
    /// double b0 = fit.Coefficients[0];
    /// </code>
    /// </example>
    public static PolynomialFitResult Fit(IReadOnlyList<double> x, IReadOnlyList<double> y, int degree = CubicDegree)
    {
        ArgumentNullException.ThrowIfNull(x);
        ArgumentNullException.ThrowIfNull(y);
        ArgumentOutOfRangeException.ThrowIfNegative(degree);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(degree, MaxDegree);
        if (x.Count != y.Count)
        {
            throw new PolynomialFitException("Cada punto necesita un caudal y un MF.");
        }

        if (x.Any(value => !double.IsFinite(value)) || y.Any(value => !double.IsFinite(value)))
        {
            throw new PolynomialFitException("Todos los caudales y MF deben ser números finitos.");
        }

        int parameters = degree + 1;
        int distinct = x.Distinct().Count();
        if (distinct < parameters)
        {
            throw new PolynomialFitException(
                string.Create(
                    CultureInfo.CurrentCulture,
                    $"Para ajustar un polinomio de grado {degree} se necesitan al menos {parameters} caudales distintos; hay {distinct}. Agrega puntos del certificado."));
        }

        // QA2-010: caudales que solo difieren en la 7.ª cifra o más allá no aportan información y vuelven inestable el ajuste.
        if (AbscissaTolerance.CountDistinct(x) < parameters)
        {
            throw new PolynomialFitException(TooCloseMessage);
        }

        double center = x.Average();
        double scale = x.Max(value => Math.Abs(value - center));
        if (scale == 0)
        {
            scale = 1;
        }

        double[,] matrix = BuildScaledVandermonde(x, center, scale, parameters);
        double[] right = [.. y];
        double[] scaledCoefficients = SolveLeastSquares(matrix, right, parameters);
        double[] coefficients = ToPowersOfX(scaledCoefficients, center, scale);
        return Summarize(x, y, coefficients, degree);
    }

    /// <summary>Evalúa un polinomio b0 + b1·x + … con el esquema de Horner.</summary>
    /// <param name="coefficients">Coeficientes en potencias crecientes.</param>
    /// <param name="x">Abscisa.</param>
    /// <returns>Valor.</returns>
    public static double Evaluate(IReadOnlyList<double> coefficients, double x)
    {
        ArgumentNullException.ThrowIfNull(coefficients);
        double result = 0;
        for (int index = coefficients.Count - 1; index >= 0; index--)
        {
            result = (result * x) + coefficients[index];
        }

        return result;
    }

    private static double[,] BuildScaledVandermonde(IReadOnlyList<double> x, double center, double scale, int parameters)
    {
        var matrix = new double[x.Count, parameters];
        for (int row = 0; row < x.Count; row++)
        {
            double z = (x[row] - center) / scale;
            double power = 1;
            for (int column = 0; column < parameters; column++)
            {
                matrix[row, column] = power;
                power *= z;
            }
        }

        return matrix;
    }

    /// <summary>
    /// Mínimos cuadrados con QR de Householder: transforma A (n×p) en R triangular superior aplicando a la vez las
    /// reflexiones a b, y resuelve R·c = (Qᵀb)[0..p) por sustitución hacia atrás.
    /// </summary>
    private static double[] SolveLeastSquares(double[,] a, double[] b, int parameters)
    {
        int rows = a.GetLength(0);
        var diagonal = new double[parameters];
        for (int k = 0; k < parameters; k++)
        {
            double norm = 0;
            for (int i = k; i < rows; i++)
            {
                norm = double.Hypot(norm, a[i, k]);
            }

            // El signo opuesto al del pivote evita la cancelación al formar el vector de Householder.
            double alpha = a[k, k] > 0 ? -norm : norm;
            diagonal[k] = alpha;
            if (norm == 0)
            {
                continue;
            }

            a[k, k] -= alpha;
            double vNormSquared = 0;
            for (int i = k; i < rows; i++)
            {
                vNormSquared += a[i, k] * a[i, k];
            }

            for (int column = k + 1; column < parameters; column++)
            {
                ReflectColumn(a, k, rows, vNormSquared, i => a[i, column], (i, value) => a[i, column] = value);
            }

            ReflectColumn(a, k, rows, vNormSquared, i => b[i], (i, value) => b[i] = value);
        }

        double largest = diagonal.Max(value => Math.Abs(value));
        if (diagonal.Any(value => Math.Abs(value) <= RankTolerance * largest))
        {
            throw new PolynomialFitException(TooCloseMessage);
        }

        var solution = new double[parameters];
        for (int row = parameters - 1; row >= 0; row--)
        {
            double sum = b[row];
            for (int column = row + 1; column < parameters; column++)
            {
                sum -= a[row, column] * solution[column];
            }

            solution[row] = sum / diagonal[row];
        }

        return solution;
    }

    // Aplica H = I − 2·v·vᵀ/(vᵀv) a una columna, con v guardado en a[k..n, k].
    private static void ReflectColumn(double[,] a, int k, int rows, double vNormSquared, Func<int, double> get, Action<int, double> set)
    {
        double dot = 0;
        for (int i = k; i < rows; i++)
        {
            dot += a[i, k] * get(i);
        }

        double factor = 2 * dot / vNormSquared;
        for (int i = k; i < rows; i++)
        {
            set(i, get(i) - (factor * a[i, k]));
        }
    }

    /// <summary>Σ c_k·((x − m)/s)^k = Σ b_j·x^j, con b_j = Σ_{k≥j} c_k·C(k, j)·(−m)^(k−j)/s^k.</summary>
    private static double[] ToPowersOfX(double[] scaled, double center, double scale)
    {
        int parameters = scaled.Length;
        var coefficients = new double[parameters];
        for (int k = 0; k < parameters; k++)
        {
            double ck = scaled[k] / Math.Pow(scale, k);
            double binomial = 1;
            for (int j = k; j >= 0; j--)
            {
                coefficients[j] += ck * binomial * Math.Pow(-center, k - j);

                // C(k, j−1) = C(k, j)·j/(k − j + 1)
                binomial = binomial * j / (k - j + 1);
            }
        }

        return coefficients;
    }

    private static PolynomialFitResult Summarize(IReadOnlyList<double> x, IReadOnlyList<double> y, double[] coefficients, int degree)
    {
        double mean = y.Average();
        double residualSquares = 0;
        double totalSquares = 0;
        var residuals = new List<PolynomialFitResidual>(x.Count);
        for (int index = 0; index < x.Count; index++)
        {
            double fitted = Evaluate(coefficients, x[index]);
            double residual = y[index] - fitted;
            residuals.Add(new PolynomialFitResidual(x[index], y[index], fitted, residual));
            residualSquares += residual * residual;
            totalSquares += (y[index] - mean) * (y[index] - mean);
        }

        int freedom = x.Count - (degree + 1);
        double? deviation = freedom > 0 ? Math.Sqrt(residualSquares / freedom) : null;
        double rSquared = totalSquares > 0 ? 1 - (residualSquares / totalSquares) : 1;
        return new PolynomialFitResult(coefficients, residuals, deviation, rSquared, degree);
    }
}
