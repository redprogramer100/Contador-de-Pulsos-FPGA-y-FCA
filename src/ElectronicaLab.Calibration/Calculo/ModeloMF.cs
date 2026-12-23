using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Calibration.Calculo;

/// <summary>
/// Vector de las magnitudes de entrada del modelo del factor del medidor.
/// Cada campo se corresponde con una fila del presupuesto de incertidumbre.
/// </summary>
public sealed class VectorEntrada
{
    // --- rama del patrón ---
    public double PulsosPatron;         // NPp
    public double DensidadPatronLectura;// rho_p lectura
    public double DensidadPatronCal;    // C_rho_p calibración
    public double DensidadPatronGrad;   // C_rho_p gradiente
    public double FactorMedidorPatron;  // MFp

    public double TempPatronLectura;    // tp lectura
    public double TempPatronCal;        // C_tp calibración
    public double TempPatronGrad;       // C_tp gradiente

    public double PresionAtmLectura;    // Pa lectura, hPa
    public double PresionAtmCal;        // C_Pa calibración
    public double PresionAtmGrad;       // C_Pa gradiente

    public double DensidadEcuacion;     // aporte del modelo de Tanaka

    public double PresionPatronLectura; // Pp lectura, Pa
    public double PresionPatronCal;     // C_Pp calibración
    public double PresionPatronGrad;    // C_Pp gradiente

    // --- rama del instrumento bajo prueba ---
    public double PulsosIbp;            // NPm
    public double TempIbpLectura;       // tm lectura
    public double TempIbpCal;           // C_tm calibración
    public double TempIbpGrad;          // C_tm gradiente

    public double PresionIbpLectura;    // Pm lectura, Pa
    public double PresionIbpCal;        // C_Pm calibración
    public double PresionIbpGrad;       // C_Pm gradiente

    public double Repetibilidad;        // CFMrep, se suma al resultado

    public VectorEntrada Clonar() => (VectorEntrada)MemberwiseClone();

    public double TemperaturaPatron => TempPatronLectura + TempPatronCal + TempPatronGrad;
    public double TemperaturaIbp => TempIbpLectura + TempIbpCal + TempIbpGrad;
    public double PresionAtmosferica => PresionAtmLectura + PresionAtmCal + PresionAtmGrad;
    public double PresionPatron => PresionPatronLectura + PresionPatronCal + PresionPatronGrad;
    public double PresionIbp => PresionIbpLectura + PresionIbpCal + PresionIbpGrad;
    public double DensidadPatron => DensidadPatronLectura + DensidadPatronCal + DensidadPatronGrad;
}

/// <summary>
/// Parámetros que permanecen fijos durante la evaluación del modelo en un punto
/// de caudal, y que por tanto no forman parte del presupuesto de incertidumbre.
/// </summary>
public sealed class ParametrosModelo
{
    public double FactorKPatron { get; init; }
    public double FactorKIbp { get; init; }
    public double DensidadReferencia { get; init; }
    public bool AplicarFactorDensidad { get; init; }
    public double CoeficienteA5 { get; init; } = Agua.A5Planilla;
}

/// <summary>
/// Modelo matemático del mensurando. Traducción directa de la celda CH6 de la
/// planilla, con el factor 1000/rho condicionado a la configuración del ensayo.
/// </summary>
public static class ModeloMF
{
    /// <summary>
    /// Evalúa el factor del medidor:
    ///
    ///   MF = [ (Np/KFp) · (1000/rho_p) · MFp · CTLp · CPLp ]
    ///        / [ (Nm/KFm) · CTLm · CPLm ] + CFMrep
    ///
    /// El factor 1000/rho_p sólo interviene en la configuración masa contra volumen.
    /// </summary>
    public static double Evaluar(VectorEntrada v, ParametrosModelo p)
    {
        double tp = v.TemperaturaPatron;
        double tm = v.TemperaturaIbp;
        double pa = v.PresionAtmosferica;

        double rhoPatron = Agua.Densidad(tp, pa, p.CoeficienteA5) + v.DensidadEcuacion;
        double rhoIbp = Agua.Densidad(tm, pa, p.CoeficienteA5) + v.DensidadEcuacion;

        double ctlPatron = rhoPatron / p.DensidadReferencia;
        double ctlIbp = rhoIbp / p.DensidadReferencia;

        double cplPatron = Agua.Cpl(v.PresionPatron, tp);
        double cplIbp = Agua.Cpl(v.PresionIbp, tm);

        double numerador = (v.PulsosPatron / p.FactorKPatron)
                         * v.FactorMedidorPatron
                         * ctlPatron
                         * cplPatron;

        if (p.AplicarFactorDensidad)
            numerador *= 1000.0 / v.DensidadPatron;

        double denominador = (v.PulsosIbp / p.FactorKIbp) * ctlIbp * cplIbp;

        return numerador / denominador + v.Repetibilidad;
    }

    /// <summary>
    /// Volumen o masa entregado por el patrón, en las unidades del IBP.
    /// </summary>
    public static double VolumenPatron(VectorEntrada v, ParametrosModelo p)
    {
        double tp = v.TemperaturaPatron;
        double rho = Agua.Densidad(tp, v.PresionAtmosferica, p.CoeficienteA5) + v.DensidadEcuacion;
        double r = (v.PulsosPatron / p.FactorKPatron)
                 * v.FactorMedidorPatron
                 * (rho / p.DensidadReferencia)
                 * Agua.Cpl(v.PresionPatron, tp);
        if (p.AplicarFactorDensidad)
            r *= 1000.0 / v.DensidadPatron;
        return r;
    }

    /// <summary>
    /// Volumen indicado por el instrumento bajo prueba, corregido a condiciones
    /// de referencia.
    /// </summary>
    public static double VolumenIbp(VectorEntrada v, ParametrosModelo p)
    {
        double tm = v.TemperaturaIbp;
        double rho = Agua.Densidad(tm, v.PresionAtmosferica, p.CoeficienteA5) + v.DensidadEcuacion;
        return (v.PulsosIbp / p.FactorKIbp)
             * (rho / p.DensidadReferencia)
             * Agua.Cpl(v.PresionIbp, tm);
    }
}
