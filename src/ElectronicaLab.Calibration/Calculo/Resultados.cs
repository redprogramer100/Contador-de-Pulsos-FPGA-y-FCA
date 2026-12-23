namespace ElectronicaLab.Calibration.Calculo;

/// <summary>
/// Resultado de una repetición individual.
/// </summary>
public sealed class ResultadoRepeticion
{
    public int Numero { get; init; }
    public double FactorMedidor { get; init; }
    public double ErrorPorcentual { get; init; }
    public double VolumenPatron { get; init; }
    public double VolumenIbp { get; init; }

    // Electrónica Lab (ADR 0009): factores de corrección de la repetición, para mostrarlos en la página "MF y error".
    public double CtlPatron { get; init; }
    public double CtlIbp { get; init; }
    public double CplPatron { get; init; }
    public double CplIbp { get; init; }
}

/// <summary>
/// Resultado consolidado de un punto de caudal. Es la fila que llega al certificado.
/// </summary>
public sealed class ResultadoPunto
{
    public string Etiqueta { get; init; } = "";

    /// <summary>Caudal medio del ensayo, en L/min o kg/min.</summary>
    public double Caudal { get; set; }

    /// <summary>Masa o volumen entregado por el patrón.</summary>
    public double VolumenPatron { get; set; }

    /// <summary>Pulsos medios del instrumento bajo prueba.</summary>
    public double PulsosIbp { get; set; }

    /// <summary>Temperatura media del fluido en el IBP, en °C.</summary>
    public double Temperatura { get; set; }

    /// <summary>Presión media en el patrón, en kPa.</summary>
    public double PresionPatron { get; set; }

    /// <summary>Presión media en el IBP, en kPa.</summary>
    public double PresionIbp { get; set; }

    /// <summary>Factor K corregido del IBP.</summary>
    public double FactorK { get; set; }

    /// <summary>Factor del medidor.</summary>
    public double FactorMedidor { get; set; }

    /// <summary>Error relativo, en por ciento.</summary>
    public double ErrorPorcentual { get; set; }

    /// <summary>Incertidumbre expandida relativa informada, en por ciento.</summary>
    public double IncertidumbrePorcentual { get; set; }

    /// <summary>Desviación típica del factor del medidor entre repeticiones.</summary>
    public double Repetibilidad { get; set; }

    public int NumeroRepeticiones { get; set; }

    public Presupuesto Presupuesto { get; set; } = new();

    public List<ResultadoRepeticion> Repeticiones { get; } = new();

    /// <summary>Avisos generados durante el cálculo de este punto.</summary>
    public List<string> Avisos { get; } = new();

    public bool EsValido { get; set; } = true;
}

/// <summary>
/// Resultado completo del servicio.
/// </summary>
public sealed class ResultadoServicio
{
    public List<ResultadoPunto> Puntos { get; } = new();

    /// <summary>Temperatura ambiente media corregida, en °C.</summary>
    public double TemperaturaAmbiente { get; set; }

    /// <summary>Humedad relativa media corregida, en %HR.</summary>
    public double HumedadAmbiente { get; set; }

    /// <summary>Presión atmosférica media corregida, en hPa.</summary>
    public double PresionAmbiente { get; set; }

    public double IncertidumbreTemperaturaAmbiente { get; set; }
    public double IncertidumbreHumedadAmbiente { get; set; }
    public double IncertidumbrePresionAmbiente { get; set; }

    /// <summary>Densidad del agua a la temperatura de referencia, en kg/m³.</summary>
    public double DensidadReferencia { get; set; }

    /// <summary>Avisos de alcance general: patrones vencidos, datos incompletos.</summary>
    public List<string> Avisos { get; } = new();

    public bool ModoExcel { get; set; }

    public DateTime CalculadoEn { get; set; } = DateTime.Now;

    public bool TieneResultados => Puntos.Any(p => p.EsValido);
}
