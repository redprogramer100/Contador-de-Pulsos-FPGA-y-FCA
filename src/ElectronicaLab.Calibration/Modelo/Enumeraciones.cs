namespace ElectronicaLab.Calibration.Modelo;

/// <summary>
/// Configuración del ensayo: qué tipo de patrón se compara contra qué tipo de IBP.
/// Equivale a la celda 'Protocol RP'!G16 de la planilla.
/// </summary>
public enum ConfiguracionEnsayo
{
    /// <summary>Patrón másico contra IBP volumétrico. Introduce el factor 1000/rho_p.</summary>
    MasaVolumen,

    /// <summary>Patrón másico contra IBP másico.</summary>
    MasaMasa,

    /// <summary>Patrón volumétrico contra IBP volumétrico.</summary>
    VolumenVolumen
}

/// <summary>
/// Magnitud que declara el IBP. Equivale a 'Protocol RP'!B15.
/// </summary>
public enum MagnitudIbp
{
    /// <summary>Factor K másico, en pulsos/kg.</summary>
    MasaKFm,

    /// <summary>Factor K volumétrico, en pulsos/L.</summary>
    VolumenKFv
}

/// <summary>
/// Tipo de evaluación de la incertidumbre según el JCGM 100:2008.
/// </summary>
public enum TipoEvaluacion
{
    /// <summary>Evaluación estadística de observaciones repetidas.</summary>
    A,

    /// <summary>Evaluación por otros medios: certificados, especificaciones, resoluciones.</summary>
    B
}

/// <summary>
/// Distribución de probabilidad asignada a una fuente, que determina el divisor
/// aplicado para obtener la incertidumbre típica.
/// </summary>
public enum Distribucion
{
    /// <summary>Rectangular. Divisor raíz de 12 cuando el dato es el ancho total del intervalo.</summary>
    Uniforme,

    /// <summary>Triangular. Divisor raíz de 24 sobre el ancho total.</summary>
    Triangular,

    /// <summary>Normal ya expresada como incertidumbre típica. Divisor 1.</summary>
    NormalK1,

    /// <summary>Normal expandida con k=2. Divisor 2.</summary>
    NormalK2,

    /// <summary>Normal expandida con k=3. Divisor 3.</summary>
    NormalK3,

    /// <summary>Desviación típica experimental de la media. Divisor raíz de n.</summary>
    TipoA
}

// Electrónica Lab (ADR 0010): dato nuevo del patrón; no existe en FlujoCal.
/// <summary>
/// Caudal con el que se evalúa el polinomio MFp(Q) del patrón. Depende de cómo se ajustó el polinomio en su
/// certificado: con el caudal que indica el propio patrón o con el del instrumento bajo prueba.
/// </summary>
public enum CaudalEvaluacionMF
{
    /// <summary>Caudal medido por el patrón (Np/KFp)/t·60, en las unidades de su KF (kg/min o L/min). Valor por defecto.</summary>
    CaudalPatron,

    /// <summary>Caudal medido por el IBP (Nm/KFm)/t·60, en L/min.</summary>
    CaudalIbp
}
