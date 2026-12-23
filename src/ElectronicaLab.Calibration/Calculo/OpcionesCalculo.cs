namespace ElectronicaLab.Calibration.Calculo;

/// <summary>
/// Opciones que gobiernan el motor de cálculo.
///
/// El modo de compatibilidad reproduce los defectos detectados en la planilla
/// DMIC-LFL-PE-01/F01, de modo que los resultados de la aplicación puedan
/// contrastarse celda por celda con los certificados ya emitidos. Para trabajo
/// nuevo debe dejarse desactivado.
/// </summary>
public sealed class OpcionesCalculo
{
    /// <summary>
    /// Cuando es verdadero se reproducen los siguientes comportamientos de la planilla:
    /// <list type="bullet">
    /// <item>La suma cuadrática omite las primeras fuentes del presupuesto
    /// (cuatro en masa-volumen, una en el volumétrico).</item>
    /// <item>La repetibilidad del presupuesto volumétrico se divide por raíz de 12
    /// en lugar de raíz de n.</item>
    /// <item>La densidad de referencia se calcula con la forma alternativa de la
    /// celda R9, en la que el factor de presión divide al término de corrección.</item>
    /// <item>La interpolación de los certificados no extrapola: fuera del rango
    /// devuelve un valor no definido.</item>
    /// </list>
    /// </summary>
    public bool ModoExcel { get; set; }

    /// <summary>Factor de cobertura. La planilla lo fija en 2.</summary>
    public double FactorCobertura { get; set; } = 2.0;

    /// <summary>Aplicar el piso de incertidumbre informada.</summary>
    public bool AplicarPiso { get; set; } = true;

    /// <summary>Piso para la configuración masa contra volumen, en por ciento.</summary>
    public double PisoMasaVolumenPct { get; set; } = 0.07;

    /// <summary>Piso para las configuraciones volumétricas, en por ciento.</summary>
    public double PisoVolumetricoPct { get; set; } = 0.08;

    /// <summary>
    /// Coeficiente a5 de la ecuación de Tanaka. La planilla usa 999.972 y el
    /// procedimiento declara 999.974950.
    /// </summary>
    public double CoeficienteA5 { get; set; } = Agua.A5Planilla;

    /// <summary>
    /// Interpretar la presión de línea capturada como bar en lugar de kPa.
    /// Sólo debe activarse para releer registros antiguos con esa confusión de unidades.
    /// </summary>
    public bool PresionLineaEnBar { get; set; }

    public OpcionesCalculo Clonar() => (OpcionesCalculo)MemberwiseClone();
}

/// <summary>
/// Incertidumbres y datos auxiliares que alimentan el presupuesto de un punto.
/// El motor los arma a partir de la biblioteca de instrumentos y de los datos
/// del ensayo.
/// </summary>
public sealed class DatosIncertidumbre
{
    /// <summary>Resolución del contador de pulsos, en pulsos.</summary>
    public double ResolucionConteo { get; set; } = 2.0;

    public double ResolucionDensidadPatron { get; set; } = 0.01;
    public double IncertidumbreDensidadPatron { get; set; } = 0.15;
    public double GradienteDensidadPatron { get; set; } = 0.01;

    public double IncertidumbreMFPatron { get; set; }

    public double ResolucionTempPatron { get; set; } = 0.01;
    public double IncertidumbreTempPatron { get; set; }
    public double GradienteTempPatron { get; set; }

    public double ResolucionPresionAtm { get; set; } = 0.1;
    public double IncertidumbrePresionAtm { get; set; }
    public double GradientePresionAtm { get; set; }

    public double IncertidumbreEcuacionTanaka { get; set; } = 0.00045;

    public double ResolucionPresionPatron { get; set; } = 0.01;
    public double IncertidumbrePresionPatron { get; set; }
    public double GradientePresionPatron { get; set; }

    public double ResolucionTempIbp { get; set; } = 0.01;
    public double IncertidumbreTempIbp { get; set; }
    public double GradienteTempIbp { get; set; }

    public double ResolucionPresionIbp { get; set; } = 0.01;
    public double IncertidumbrePresionIbp { get; set; }
    public double GradientePresionIbp { get; set; }

    public double DesviacionRepetibilidad { get; set; }
    public int NumeroRepeticiones { get; set; } = 1;
}
