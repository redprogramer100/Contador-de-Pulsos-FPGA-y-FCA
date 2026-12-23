namespace ElectronicaLab.Application.InstrumentLibrary;

/// <summary>
/// Cuándo dos abscisas de un certificado (caudales o indicaciones) cuentan como la misma (QA2-010). Se usa una tolerancia
/// relativa al mayor valor absoluto de la lista: <see cref="RelativeTolerance"/> = 10⁻⁶, es decir, 1 ppm. Con caudales
/// de hasta 1600 L/min equivale a 0,0016 L/min, muy por debajo de la resolución de cualquier certificado (que trae
/// caudales con 3 o 4 cifras significativas), y muy por encima del error de redondeo de un <see cref="double"/>
/// (≈ 2·10⁻¹⁶ relativo), así que dos puntos que la superan son de verdad distintos y no estropean el ajuste cúbico.
/// </summary>
public static class AbscissaTolerance
{
    /// <summary>Separación relativa mínima entre dos abscisas distintas (respecto al mayor |x| de la lista).</summary>
    public const double RelativeTolerance = 1e-6;

    /// <summary>Tolerancia absoluta para una lista: <see cref="RelativeTolerance"/> · máx |x|.</summary>
    /// <param name="values">Abscisas (los valores no finitos se ignoran).</param>
    /// <returns>Tolerancia (0 si la lista está vacía o es toda cero).</returns>
    public static double For(IEnumerable<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        double largest = values.Where(double.IsFinite).Select(Math.Abs).DefaultIfEmpty(0).Max();
        return RelativeTolerance * largest;
    }

    /// <summary>
    /// Agrupa las abscisas que distan como mucho la tolerancia de su vecina (en orden creciente) y devuelve cada grupo.
    /// </summary>
    /// <param name="values">Abscisas finitas.</param>
    /// <returns>Grupos en orden creciente; un grupo con más de un valor son abscisas «repetidas».</returns>
    public static IReadOnlyList<IReadOnlyList<double>> Group(IEnumerable<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        List<double> sorted = values.Where(double.IsFinite).Order().ToList();
        double tolerance = For(sorted);
        var groups = new List<IReadOnlyList<double>>();
        List<double>? current = null;
        foreach (double value in sorted)
        {
            if (current is not null && value - current[^1] <= tolerance)
            {
                current.Add(value);
                continue;
            }

            current = [value];
            groups.Add(current);
        }

        return groups;
    }

    /// <summary>Número de abscisas distintas según la tolerancia.</summary>
    /// <param name="values">Abscisas finitas.</param>
    /// <returns>Cantidad de grupos.</returns>
    public static int CountDistinct(IEnumerable<double> values) => Group(values).Count;
}
