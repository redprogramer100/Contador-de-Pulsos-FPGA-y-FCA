using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Calibration.Calculo;

/// <summary>
/// Una fila del presupuesto de incertidumbre.
/// </summary>
public sealed class FuenteIncertidumbre
{
    public string Nombre { get; init; } = "";
    public string Unidad { get; init; } = "";
    public string Origen { get; init; } = "";

    /// <summary>Valor nominal de la magnitud de entrada.</summary>
    public double Valor { get; init; }

    /// <summary>Incertidumbre tal como la declara la fuente, antes de dividir.</summary>
    public double IncertidumbreOriginal { get; init; }

    public TipoEvaluacion Tipo { get; init; } = TipoEvaluacion.B;
    public Distribucion Distribucion { get; init; } = Distribucion.Uniforme;

    /// <summary>Número de observaciones, sólo relevante para las fuentes de tipo A.</summary>
    public int Observaciones { get; init; } = 1;

    /// <summary>Grados de libertad asignados.</summary>
    public int GradosLibertad { get; init; } = 50_000;

    /// <summary>Incertidumbre típica u(xi), ya dividida por el factor de la distribución.</summary>
    public double IncertidumbreTipica { get; set; }

    /// <summary>Coeficiente de sensibilidad, obtenido por diferencias finitas.</summary>
    public double Ci { get; set; }

    /// <summary>Contribución ci·u(xi).</summary>
    public double Contribucion { get; set; }

    /// <summary>Contribución al cuadrado.</summary>
    public double ContribucionCuadrada => Contribucion * Contribucion;

    /// <summary>Aporte porcentual a la varianza combinada.</summary>
    public double AportePorcentual { get; set; }

    /// <summary>
    /// Falso cuando el modo de compatibilidad excluye la fuente de la suma,
    /// tal como hace la planilla con las primeras filas del rango.
    /// </summary>
    public bool IncluidaEnSuma { get; set; } = true;

    /// <summary>
    /// Divisor correspondiente a la distribución declarada.
    /// </summary>
    public double Divisor() => Distribucion switch
    {
        Distribucion.Uniforme => Math.Sqrt(12.0),
        Distribucion.Triangular => Math.Sqrt(24.0),
        Distribucion.NormalK1 => 1.0,
        Distribucion.NormalK2 => 2.0,
        Distribucion.NormalK3 => 3.0,
        Distribucion.TipoA => Math.Sqrt(Math.Max(1, Observaciones)),
        _ => 1.0
    };
}

/// <summary>
/// Presupuesto de incertidumbre completo de un punto de caudal.
/// </summary>
public sealed class Presupuesto
{
    public List<FuenteIncertidumbre> Fuentes { get; } = new();

    /// <summary>Valor del mensurando en el punto nominal.</summary>
    public double Mensurando { get; set; }

    /// <summary>Incertidumbre típica combinada.</summary>
    public double IncertidumbreCombinada { get; set; }

    /// <summary>Factor de cobertura aplicado.</summary>
    public double FactorCobertura { get; set; } = 2.0;

    /// <summary>Incertidumbre expandida, en unidades del mensurando.</summary>
    public double IncertidumbreExpandida { get; set; }

    /// <summary>Incertidumbre expandida relativa, en por ciento.</summary>
    public double IncertidumbreRelativa { get; set; }

    /// <summary>Incertidumbre finalmente informada, tras aplicar el piso.</summary>
    public double IncertidumbreReportada { get; set; }

    /// <summary>Grados de libertad efectivos por Welch-Satterthwaite.</summary>
    public double GradosLibertadEfectivos { get; set; }

    /// <summary>Verdadero si el piso de incertidumbre modificó el valor informado.</summary>
    public bool PisoAplicado { get; set; }
}

/// <summary>
/// Construye el presupuesto de incertidumbre de un punto de caudal, calculando
/// los coeficientes de sensibilidad por diferencias finitas sobre el modelo.
/// </summary>
public static class ConstructorPresupuesto
{
    /// <summary>
    /// Selector que aplica una perturbación a una copia del vector de entrada.
    /// </summary>
    public delegate void Perturbacion(VectorEntrada v, double delta);

    private sealed record Definicion(
        string Nombre,
        string Unidad,
        string Origen,
        Func<VectorEntrada, double> Valor,
        double IncertidumbreOriginal,
        TipoEvaluacion Tipo,
        Distribucion Distribucion,
        Perturbacion Aplicar,
        int Observaciones = 1,
        int GradosLibertad = 50_000,
        bool SoloMasaVolumen = false);

    /// <summary>
    /// Genera el presupuesto y resuelve la combinación y la expansión.
    /// </summary>
    public static Presupuesto Construir(
        VectorEntrada nominal,
        ParametrosModelo parametros,
        DatosIncertidumbre datos,
        OpcionesCalculo opciones)
    {
        bool masaVolumen = parametros.AplicarFactorDensidad;

        var definiciones = new List<Definicion>
        {
            new("NPp", "pulsos", "Mediciones",
                v => v.PulsosPatron, datos.ResolucionConteo, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PulsosPatron += d),

            new("rho_p lectura", "kg/m³", "Equipo",
                v => v.DensidadPatronLectura, datos.ResolucionDensidadPatron, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.DensidadPatronLectura += d, SoloMasaVolumen: true),

            new("C_rho_p calibración", "kg/m³", "Certificado",
                v => v.DensidadPatronCal, datos.IncertidumbreDensidadPatron, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.DensidadPatronCal += d, SoloMasaVolumen: true),

            new("C_rho_p gradiente", "kg/m³", "Mediciones",
                v => v.DensidadPatronGrad, datos.GradienteDensidadPatron, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.DensidadPatronGrad += d, SoloMasaVolumen: true),

            new("MFp", "adimensional", "Certificado",
                v => v.FactorMedidorPatron, datos.IncertidumbreMFPatron, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.FactorMedidorPatron += d),

            new("tp lectura", "°C", "Equipo",
                v => v.TempPatronLectura, datos.ResolucionTempPatron, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.TempPatronLectura += d),

            new("C_tp calibración", "°C", "Certificado",
                v => v.TempPatronCal, datos.IncertidumbreTempPatron, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.TempPatronCal += d),

            new("C_tp gradiente", "°C", "Mediciones",
                v => v.TempPatronGrad, datos.GradienteTempPatron, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.TempPatronGrad += d),

            new("Pa lectura", "hPa", "Equipo",
                v => v.PresionAtmLectura, datos.ResolucionPresionAtm, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PresionAtmLectura += d),

            new("C_Pa calibración", "hPa", "Certificado",
                v => v.PresionAtmCal, datos.IncertidumbrePresionAtm, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.PresionAtmCal += d),

            new("C_Pa gradiente", "hPa", "Mediciones",
                v => v.PresionAtmGrad, datos.GradientePresionAtm, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PresionAtmGrad += d),

            new("rho ecuación", "kg/m³", "Tanaka",
                v => v.DensidadEcuacion, datos.IncertidumbreEcuacionTanaka, TipoEvaluacion.B, Distribucion.NormalK1,
                (v, d) => v.DensidadEcuacion += d),

            new("Pp lectura", "Pa", "Equipo",
                v => v.PresionPatronLectura, datos.ResolucionPresionPatron, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PresionPatronLectura += d),

            new("C_Pp calibración", "Pa", "Certificado",
                v => v.PresionPatronCal, datos.IncertidumbrePresionPatron, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.PresionPatronCal += d),

            new("C_Pp gradiente", "Pa", "Mediciones",
                v => v.PresionPatronGrad, datos.GradientePresionPatron, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PresionPatronGrad += d),

            new("NPm", "pulsos", "Mediciones",
                v => v.PulsosIbp, datos.ResolucionConteo, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PulsosIbp += d),

            new("tm lectura", "°C", "Equipo",
                v => v.TempIbpLectura, datos.ResolucionTempIbp, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.TempIbpLectura += d),

            new("C_tm calibración", "°C", "Certificado",
                v => v.TempIbpCal, datos.IncertidumbreTempIbp, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.TempIbpCal += d),

            new("C_tm gradiente", "°C", "Mediciones",
                v => v.TempIbpGrad, datos.GradienteTempIbp, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.TempIbpGrad += d),

            new("Pm lectura", "Pa", "Equipo",
                v => v.PresionIbpLectura, datos.ResolucionPresionIbp, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PresionIbpLectura += d),

            new("C_Pm calibración", "Pa", "Certificado",
                v => v.PresionIbpCal, datos.IncertidumbrePresionIbp, TipoEvaluacion.B, Distribucion.NormalK2,
                (v, d) => v.PresionIbpCal += d),

            new("C_Pm gradiente", "Pa", "Mediciones",
                v => v.PresionIbpGrad, datos.GradientePresionIbp, TipoEvaluacion.B, Distribucion.Uniforme,
                (v, d) => v.PresionIbpGrad += d),

            new("CFMrep", "adimensional", "Mediciones",
                v => v.Repetibilidad, datos.DesviacionRepetibilidad, TipoEvaluacion.A, Distribucion.TipoA,
                (v, d) => v.Repetibilidad += d,
                Observaciones: datos.NumeroRepeticiones,
                GradosLibertad: Math.Max(1, datos.NumeroRepeticiones - 1))
        };

        var presupuesto = new Presupuesto
        {
            FactorCobertura = opciones.FactorCobertura
        };

        double mfNominal = ModeloMF.Evaluar(nominal, parametros);
        presupuesto.Mensurando = mfNominal;

        // Índice de las fuentes que la planilla deja fuera de la suma.
        // En el presupuesto masa-volumen omite las cuatro primeras;
        // en el volumétrico omite solamente NPp.
        int omitidas = opciones.ModoExcel ? (masaVolumen ? 4 : 1) : 0;

        int indice = 0;
        foreach (var d in definiciones)
        {
            if (d.SoloMasaVolumen && !masaVolumen)
                continue;

            var fuente = new FuenteIncertidumbre
            {
                Nombre = d.Nombre,
                Unidad = d.Unidad,
                Origen = d.Origen,
                Valor = d.Valor(nominal),
                IncertidumbreOriginal = d.IncertidumbreOriginal,
                Tipo = d.Tipo,
                Distribucion = d.Distribucion,
                Observaciones = d.Observaciones,
                GradosLibertad = d.GradosLibertad
            };

            // La planilla divide la repetibilidad del presupuesto volumétrico
            // por raíz de 12 en lugar de raíz de n. El modo de compatibilidad
            // reproduce ese comportamiento.
            double divisor = (opciones.ModoExcel && !masaVolumen && d.Tipo == TipoEvaluacion.A)
                ? Math.Sqrt(12.0)
                : fuente.Divisor();

            fuente.IncertidumbreTipica = divisor == 0 ? 0 : d.IncertidumbreOriginal / divisor;

            // Coeficiente de sensibilidad por diferencia finita hacia adelante,
            // con paso igual a la incertidumbre típica, tal como hace la planilla.
            if (fuente.IncertidumbreTipica != 0)
            {
                var perturbado = nominal.Clonar();
                d.Aplicar(perturbado, fuente.IncertidumbreTipica);
                double mfPerturbado = ModeloMF.Evaluar(perturbado, parametros);
                fuente.Ci = (mfPerturbado - mfNominal) / fuente.IncertidumbreTipica;
            }
            else
            {
                fuente.Ci = 0;
            }

            fuente.Contribucion = fuente.Ci * fuente.IncertidumbreTipica;
            fuente.IncluidaEnSuma = indice >= omitidas;

            presupuesto.Fuentes.Add(fuente);
            indice++;
        }

        double varianza = presupuesto.Fuentes
            .Where(f => f.IncluidaEnSuma)
            .Sum(f => f.ContribucionCuadrada);

        presupuesto.IncertidumbreCombinada = Math.Sqrt(varianza);

        foreach (var f in presupuesto.Fuentes)
            f.AportePorcentual = varianza > 0 ? f.ContribucionCuadrada * 100.0 / varianza : 0;

        presupuesto.GradosLibertadEfectivos = WelchSatterthwaite(presupuesto);
        presupuesto.IncertidumbreExpandida = presupuesto.IncertidumbreCombinada * opciones.FactorCobertura;

        presupuesto.IncertidumbreRelativa = mfNominal != 0
            ? presupuesto.IncertidumbreExpandida / Math.Abs(mfNominal) * 100.0
            : 0;

        double piso = masaVolumen ? opciones.PisoMasaVolumenPct : opciones.PisoVolumetricoPct;
        if (opciones.AplicarPiso && presupuesto.IncertidumbreRelativa < piso)
        {
            presupuesto.IncertidumbreReportada = piso;
            presupuesto.PisoAplicado = true;
        }
        else
        {
            presupuesto.IncertidumbreReportada = presupuesto.IncertidumbreRelativa;
        }

        return presupuesto;
    }

    /// <summary>
    /// Grados de libertad efectivos por la fórmula de Welch-Satterthwaite.
    /// La planilla no lo usa, pero se calcula para poder informarlo.
    /// </summary>
    private static double WelchSatterthwaite(Presupuesto p)
    {
        double uc = p.IncertidumbreCombinada;
        if (uc <= 0) return 0;

        double suma = 0;
        foreach (var f in p.Fuentes.Where(f => f.IncluidaEnSuma))
        {
            if (f.GradosLibertad <= 0) continue;
            double c = f.ContribucionCuadrada;
            suma += c * c / f.GradosLibertad;
        }

        if (suma <= 0) return double.PositiveInfinity;
        return Math.Pow(uc, 4) / suma;
    }
}
