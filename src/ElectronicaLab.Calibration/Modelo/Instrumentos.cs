using System.Text.Json.Serialization;

namespace ElectronicaLab.Calibration.Modelo;

/// <summary>
/// Un punto del certificado de calibración de un instrumento auxiliar:
/// lectura indicada, corrección a aplicar e incertidumbre expandida asociada.
/// Equivale a una fila de las tablas de la hoja 'Calibration Certificate'.
/// </summary>
public sealed class PuntoCertificado
{
    public double Indicacion { get; set; }
    public double Correccion { get; set; }
    public double Incertidumbre { get; set; }

    public PuntoCertificado() { }

    public PuntoCertificado(double indicacion, double correccion, double incertidumbre)
    {
        Indicacion = indicacion;
        Correccion = correccion;
        Incertidumbre = incertidumbre;
    }
}

// Electrónica Lab (ADR 0010): tipo nuevo, no existe en FlujoCal.
/// <summary>
/// Un punto del certificado de calibración de un medidor patrón: caudal, factor del medidor obtenido y, si el
/// certificado la declara, su incertidumbre expandida.
/// </summary>
public sealed class PuntoCertificadoPatron
{
    /// <summary>Caudal del punto, en las unidades con que se evalúa MFp(Q).</summary>
    public double Caudal { get; set; }

    /// <summary>Factor del medidor del patrón en ese caudal.</summary>
    public double FactorMedidor { get; set; }

    /// <summary>Incertidumbre expandida del MF del punto (opcional; <c>null</c> si el certificado no la da).</summary>
    public double? Incertidumbre { get; set; }

    public PuntoCertificadoPatron() { }

    public PuntoCertificadoPatron(double caudal, double factorMedidor, double? incertidumbre = null)
    {
        Caudal = caudal;
        FactorMedidor = factorMedidor;
        Incertidumbre = incertidumbre;
    }
}

/// <summary>
/// Recta ajustada por mínimos cuadrados, del tipo y = m·x + b.
/// La planilla la obtiene con SLOPE e INTERCEPT sobre los puntos del certificado.
/// </summary>
public sealed class RectaAjuste
{
    public double Pendiente { get; set; }
    public double Interseccion { get; set; }

    public RectaAjuste() { }

    public RectaAjuste(double pendiente, double interseccion)
    {
        Pendiente = pendiente;
        Interseccion = interseccion;
    }

    public double Evaluar(double x) => Pendiente * x + Interseccion;

    /// <summary>
    /// Ajusta una recta por mínimos cuadrados. Réplica de SLOPE e INTERCEPT.
    /// </summary>
    public static RectaAjuste Ajustar(IReadOnlyList<double> x, IReadOnlyList<double> y)
    {
        if (x.Count != y.Count)
            throw new ArgumentException("Las series x e y deben tener la misma longitud.");
        if (x.Count < 2)
            throw new ArgumentException("Se requieren al menos dos puntos para ajustar una recta.");

        double mx = x.Average();
        double my = y.Average();
        double sxy = 0, sxx = 0;
        for (int i = 0; i < x.Count; i++)
        {
            double dx = x[i] - mx;
            sxy += dx * (y[i] - my);
            sxx += dx * dx;
        }

        if (sxx == 0)
            return new RectaAjuste(0, my);

        double m = sxy / sxx;
        return new RectaAjuste(m, my - m * mx);
    }
}

/// <summary>
/// Instrumento auxiliar: sensor de temperatura, de presión, densímetro o
/// estación climática. Aporta la corrección de la lectura y su incertidumbre.
/// </summary>
public sealed class InstrumentoAuxiliar
{
    public string Codigo { get; set; } = "";
    public string Descripcion { get; set; } = "";
    public string Marca { get; set; } = "";
    public string Modelo { get; set; } = "";
    public string NumeroSerie { get; set; } = "";
    public string Certificado { get; set; } = "";
    public string Origen { get; set; } = "IBMETRO, Bolivia";
    public DateTime FechaCalibracion { get; set; }
    public int VigenciaAnios { get; set; } = 1;

    /// <summary>Resolución del instrumento, en sus propias unidades.</summary>
    public double Resolucion { get; set; }

    public string Unidad { get; set; } = "";

    /// <summary>Puntos del certificado, ordenados por indicación creciente.</summary>
    public List<PuntoCertificado> Puntos { get; set; } = new();

    [JsonIgnore]
    public DateTime ProximaCalibracion => FechaCalibracion.AddYears(VigenciaAnios);

    public bool EstaVigente(DateTime fecha) => ProximaCalibracion > fecha;

    /// <summary>
    /// Corrección interpolada linealmente entre los dos puntos del certificado
    /// que rodean a la lectura. Réplica de la construcción MATCH + INDEX de la planilla.
    /// </summary>
    /// <param name="lectura">Valor indicado por el instrumento.</param>
    /// <param name="extrapolar">
    /// Si es verdadero, las lecturas fuera del rango del certificado se resuelven
    /// con el segmento extremo más cercano. Si es falso se replica el comportamiento
    /// de la planilla, que devuelve error.
    /// </param>
    public double CorreccionInterpolada(double lectura, bool extrapolar = true)
        => Interpolar(lectura, p => p.Correccion, extrapolar);

    /// <summary>
    /// Incertidumbre expandida interpolada para la lectura dada.
    /// </summary>
    public double IncertidumbreInterpolada(double lectura, bool extrapolar = true)
        => Interpolar(lectura, p => p.Incertidumbre, extrapolar);

    private double Interpolar(double x, Func<PuntoCertificado, double> selector, bool extrapolar)
    {
        if (Puntos.Count == 0)
            return 0;
        if (Puntos.Count == 1)
            return selector(Puntos[0]);

        var orden = Puntos.OrderBy(p => p.Indicacion).ToList();

        if (x <= orden[0].Indicacion)
        {
            if (!extrapolar && x < orden[0].Indicacion)
                return double.NaN;
            return Segmento(orden[0], orden[1], x, selector);
        }

        for (int i = 0; i < orden.Count - 1; i++)
        {
            if (x <= orden[i + 1].Indicacion)
                return Segmento(orden[i], orden[i + 1], x, selector);
        }

        if (!extrapolar)
            return double.NaN;

        return Segmento(orden[^2], orden[^1], x, selector);
    }

    private static double Segmento(PuntoCertificado p0, PuntoCertificado p1,
                                   double x, Func<PuntoCertificado, double> selector)
    {
        double x0 = p0.Indicacion, x1 = p1.Indicacion;
        double y0 = selector(p0), y1 = selector(p1);
        if (x1 == x0)
            return y0;
        return y0 + (x - x0) / (x1 - x0) * (y1 - y0);
    }

    /// <summary>
    /// Recta que transforma la lectura indicada en lectura corregida,
    /// es decir el ajuste de (indicación + corrección) contra indicación.
    /// La planilla la usa para las condiciones ambientales.
    /// </summary>
    public RectaAjuste RectaCorreccionMedicion()
    {
        var orden = Puntos.OrderBy(p => p.Indicacion).ToList();
        var x = orden.Select(p => p.Indicacion).ToList();
        var y = orden.Select(p => p.Indicacion + p.Correccion).ToList();
        return RectaAjuste.Ajustar(x, y);
    }

    /// <summary>
    /// Recta que devuelve la incertidumbre expandida en función de la lectura.
    /// </summary>
    public RectaAjuste RectaIncertidumbre()
    {
        var orden = Puntos.OrderBy(p => p.Indicacion).ToList();
        var x = orden.Select(p => p.Indicacion).ToList();
        var y = orden.Select(p => p.Incertidumbre).ToList();
        return RectaAjuste.Ajustar(x, y);
    }
}

/// <summary>
/// Medidor de flujo patrón. Su factor de medidor no es constante sino un
/// polinomio cúbico en el caudal, ajustado sobre los puntos de su certificado.
/// </summary>
public sealed class PatronFlujo
{
    public string Codigo { get; set; } = "";
    public string Descripcion { get; set; } = "";
    public string Marca { get; set; } = "";
    public string Modelo { get; set; } = "";
    public string NumeroSerie { get; set; } = "";
    public string Certificado { get; set; } = "";
    public string Origen { get; set; } = "";
    public DateTime FechaCalibracion { get; set; }
    public int VigenciaAnios { get; set; } = 3;
    public double Resolucion { get; set; } = 0.01;
    public string Unidad { get; set; } = "kg";

    /// <summary>Indica si el patrón entrega masa. Determina si aplica el factor 1000/rho.</summary>
    public bool EsMasico { get; set; } = true;

    /// <summary>Coeficientes b0, b1, b2, b3 del polinomio MFp(Q).</summary>
    public double[] Coeficientes { get; set; } = { 1.0, 0.0, 0.0, 0.0 };

    /// <summary>Incertidumbre expandida (k=2) del factor del medidor patrón.</summary>
    public double IncertidumbreMF { get; set; }

    /// <summary>Incertidumbre expandida (k=2) de la densidad que reporta el patrón, en kg/m³.</summary>
    public double IncertidumbreDensidad { get; set; } = 0.15;

    // Electrónica Lab (ADR 0010): los dos campos siguientes no existen en FlujoCal. Tienen valor por defecto para que un
    // instrumentos.json de FlujoCal (sin ellos) siga cargando igual, y FlujoCal ignora los campos que no conoce.

    /// <summary>
    /// Caudal con el que se evalúa MFp(Q): el del patrón (por defecto: la celda B26 de la planilla, confirmada por el
    /// usuario, es el caudal del patrón; también lo toman los archivos sin este campo) o el del IBP.
    /// </summary>
    public CaudalEvaluacionMF CaudalEvaluacion { get; set; } = CaudalEvaluacionMF.CaudalPatron;

    /// <summary>
    /// Puntos del certificado del patrón (caudal, MF y su incertidumbre), a partir de los cuales la aplicación ajusta
    /// el polinomio cúbico <see cref="Coeficientes"/>. El caudal va en las unidades indicadas por <see cref="CaudalEvaluacion"/>.
    /// </summary>
    public List<PuntoCertificadoPatron> PuntosCertificado { get; set; } = new();

    [JsonIgnore]
    public DateTime ProximaCalibracion => FechaCalibracion.AddYears(VigenciaAnios);

    public bool EstaVigente(DateTime fecha) => ProximaCalibracion > fecha;

    /// <summary>
    /// Factor del medidor patrón evaluado al caudal indicado.
    /// MFp(Q) = b0 + b1·Q + b2·Q² + b3·Q³
    /// </summary>
    public double FactorMedidor(double caudal)
    {
        double r = 0;
        for (int i = Coeficientes.Length - 1; i >= 0; i--)
            r = r * caudal + Coeficientes[i];
        return r;
    }
}
