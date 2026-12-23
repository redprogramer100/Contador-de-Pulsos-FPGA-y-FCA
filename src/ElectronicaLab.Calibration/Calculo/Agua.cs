namespace ElectronicaLab.Calibration.Calculo;

/// <summary>
/// Propiedades del agua según Tanaka et al. (2001), en la forma implementada por
/// la planilla DMIC-LFL-PE-01/F01: ecuación base más corrección por presión
/// atmosférica y por saturación de aire.
/// </summary>
public static class Agua
{
    public const double A1 = 3.983035;    // °C
    public const double A2 = 301.797;     // °C
    public const double A3 = 522528.9;    // °C²
    public const double A4 = 69.34881;    // °C

    /// <summary>Coeficiente a5 usado por la planilla, en kg/m³.</summary>
    public const double A5Planilla = 999.972;

    /// <summary>Coeficiente a5 declarado en el procedimiento DMIC-LFL-PE-04, en kg/m³.</summary>
    public const double A5Procedimiento = 999.974950;

    /// <summary>Presión atmosférica normal, en Pa.</summary>
    public const double PresionNormalPa = 101325.0;

    /// <summary>
    /// Factor de compresibilidad del agua, en 1/Pa.
    /// F(t) = 50.74e-11 − 0.326e-11·t + 0.00416e-11·t²
    /// </summary>
    public static double FactorCompresibilidad(double temperaturaC)
        => 0.0000000005074
         - 0.00000000000326 * temperaturaC
         + 0.0000000000000416 * temperaturaC * temperaturaC;

    /// <summary>
    /// Corrección por agua saturada de aire, en kg/m³.
    /// s(t) = −0.004612 + 0.000106·t
    /// </summary>
    public static double CorreccionAireDisuelto(double temperaturaC)
        => -0.004612 + 0.000106 * temperaturaC;

    /// <summary>
    /// Término entre corchetes de la ecuación de Tanaka, adimensional.
    /// </summary>
    public static double TerminoTanaka(double temperaturaC)
    {
        double t = temperaturaC;
        return 1.0 - ((t - A1) * (t - A1) * (t + A2)) / (A3 * (t + A4));
    }

    /// <summary>
    /// Densidad del agua en kg/m³, con corrección por presión atmosférica y por
    /// aire disuelto. Es la forma de la celda S34 de la planilla.
    /// </summary>
    /// <param name="temperaturaC">Temperatura del agua, en °C.</param>
    /// <param name="presionAtmHpa">Presión atmosférica, en hPa.</param>
    /// <param name="a5">Coeficiente a5 a emplear.</param>
    public static double Densidad(double temperaturaC, double presionAtmHpa, double a5 = A5Planilla)
    {
        double deltaP = presionAtmHpa * 100.0 - PresionNormalPa;
        double factorP = 1.0 + FactorCompresibilidad(temperaturaC) * deltaP;
        return a5 * TerminoTanaka(temperaturaC) * factorP + CorreccionAireDisuelto(temperaturaC);
    }

    /// <summary>
    /// Variante de la densidad en la que el factor de presión divide al término
    /// de corrección en lugar de multiplicar a toda la expresión. Es la forma que
    /// emplea la celda R9 de la planilla para la densidad de referencia.
    /// Se conserva únicamente para el modo de compatibilidad.
    /// </summary>
    public static double DensidadFormaR9(double temperaturaC, double presionAtmHpa, double a5 = A5Planilla)
    {
        double t = temperaturaC;
        double deltaP = presionAtmHpa * 100.0 - PresionNormalPa;
        double denominador = A3 * (t + A4) * (1.0 + deltaP * FactorCompresibilidad(t));
        double termino = 1.0 - ((t - A1) * (t - A1) * (t + A2)) / denominador;
        return a5 * termino + CorreccionAireDisuelto(t);
    }

    /// <summary>
    /// Corrección por temperatura del líquido: CTL = rho(t) / rho(Tref).
    /// </summary>
    public static double Ctl(double densidadLinea, double densidadReferencia)
        => densidadLinea / densidadReferencia;

    /// <summary>
    /// Corrección por presión del líquido: CPL = 1 / (1 − P·F(t)).
    /// </summary>
    /// <param name="presionPa">Presión manométrica de línea, en Pa.</param>
    /// <param name="temperaturaC">Temperatura del agua, en °C.</param>
    public static double Cpl(double presionPa, double temperaturaC)
        => 1.0 / (1.0 - presionPa * FactorCompresibilidad(temperaturaC));
}
