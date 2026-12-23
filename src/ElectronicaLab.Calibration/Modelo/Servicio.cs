using System.Text.Json.Serialization;

namespace ElectronicaLab.Calibration.Modelo;

/// <summary>
/// Lectura de las condiciones ambientales del laboratorio.
/// </summary>
public sealed class CondicionAmbiental
{
    /// <summary>Temperatura ambiente indicada, en °C.</summary>
    public double Temperatura { get; set; }

    /// <summary>Humedad relativa indicada, en %HR.</summary>
    public double Humedad { get; set; }

    /// <summary>Presión atmosférica indicada, en hPa.</summary>
    public double Presion { get; set; }

    public CondicionAmbiental Clonar() => new()
    {
        Temperatura = Temperatura,
        Humedad = Humedad,
        Presion = Presion
    };
}

/// <summary>
/// Una repetición del ensayo a un caudal dado. Equivale a una fila de datos
/// crudos de la hoja 'Protocol RP'.
/// </summary>
public sealed class Repeticion
{
    /// <summary>
    /// Caudal nominal de la prueba, expresado en las mismas unidades en que se
    /// ajustó el polinomio del patrón. Para el Coriolis FL PR 03 son kg/min, con
    /// un intervalo válido de 165 a 3009.
    /// No es un dato informativo: es la abscisa con la que se evalúa MFp(Q).
    /// </summary>
    public double CaudalNominal { get; set; }

    /// <summary>Pulsos contados en el patrón.</summary>
    public double PulsosPatron { get; set; }

    /// <summary>Temperatura del agua en el patrón, en °C.</summary>
    public double TemperaturaPatron { get; set; }

    /// <summary>Presión de línea en el patrón, en kPa.</summary>
    public double PresionPatronKpa { get; set; }

    /// <summary>Pulsos contados en el instrumento bajo prueba.</summary>
    public double PulsosIbp { get; set; }

    /// <summary>Temperatura del agua en el IBP, en °C.</summary>
    public double TemperaturaIbp { get; set; }

    /// <summary>Presión de línea en el IBP, en kPa.</summary>
    public double PresionIbpKpa { get; set; }

    /// <summary>Duración de la prueba, en segundos.</summary>
    public double TiempoSegundos { get; set; }

    /// <summary>
    /// Verdadero si la fila tiene datos utilizables. Las filas vacías se ignoran,
    /// igual que hace la planilla con su comprobación contra cero.
    /// </summary>
    [JsonIgnore]
    public bool TieneDatos =>
        PulsosPatron > 0 && PulsosIbp > 0 && TiempoSegundos > 0;

    public Repeticion Clonar() => (Repeticion)MemberwiseClone();
}

/// <summary>
/// Un punto de caudal del ensayo, con sus repeticiones y sus condiciones
/// ambientales de inicio y de fin. Equivale a un bloque de 62 filas de la
/// hoja 'Uncertainty'.
/// </summary>
public sealed class PuntoCaudal
{
    public string Etiqueta { get; set; } = "Qn1";

    public CondicionAmbiental AmbienteInicial { get; set; } = new();
    public CondicionAmbiental AmbienteFinal { get; set; } = new();

    public List<Repeticion> Repeticiones { get; set; } = new();

    [JsonIgnore]
    public IEnumerable<Repeticion> RepeticionesValidas => Repeticiones.Where(r => r.TieneDatos);

    public PuntoCaudal Clonar() => new()
    {
        Etiqueta = Etiqueta,
        AmbienteInicial = AmbienteInicial.Clonar(),
        AmbienteFinal = AmbienteFinal.Clonar(),
        Repeticiones = Repeticiones.Select(r => r.Clonar()).ToList()
    };
}

/// <summary>
/// Datos del instrumento bajo prueba.
/// </summary>
public sealed class DatosEquipo
{
    public string Marca { get; set; } = "";
    public string Modelo { get; set; } = "";
    public string NumeroSerie { get; set; } = "";
    public string CodigoInterno { get; set; } = "";
    public string AjusteCero { get; set; } = "";
    public string Frecuencia { get; set; } = "";
    public double CapacidadNominal { get; set; }
}

/// <summary>
/// Datos administrativos del servicio.
/// </summary>
public sealed class DatosServicio
{
    public string Empresa { get; set; } = "";
    public string NumeroCotizacion { get; set; } = "";
    public string NumeroCertificado { get; set; } = "";
    public string NumeroServicio { get; set; } = "";
    public string HojaRegistro { get; set; } = "";
    public DateTime FechaCalibracion { get; set; } = DateTime.Today;
    public string CalibradoPor { get; set; } = "";
    public string Observaciones { get; set; } = "";
    public bool EnCondicionesDeCalibrar { get; set; } = true;
}

/// <summary>
/// Un servicio completo de calibración: todo lo que la planilla reparte entre
/// 'Protocol RP', 'Uncertainty' y las hojas de patrones.
/// Es la unidad que se guarda y se abre como archivo JSON.
/// </summary>
public sealed class Servicio
{
    /// <summary>Versión del formato de archivo, para migraciones futuras.</summary>
    public int Version { get; set; } = 1;

    public DatosServicio Datos { get; set; } = new();
    public DatosEquipo Equipo { get; set; } = new();

    public ConfiguracionEnsayo Configuracion { get; set; } = ConfiguracionEnsayo.MasaVolumen;
    public MagnitudIbp Magnitud { get; set; } = MagnitudIbp.VolumenKFv;

    /// <summary>Código del patrón seleccionado de la biblioteca.</summary>
    public string CodigoPatron { get; set; } = "";

    /// <summary>Factor K del patrón configurado en el sistema, en pulsos/kg o pulsos/L.</summary>
    public double FactorKPatron { get; set; }

    /// <summary>Factor K configurado en el IBP, en pulsos/kg o pulsos/L.</summary>
    public double FactorKIbp { get; set; }

    /// <summary>Temperatura de referencia del ensayo, en °C.</summary>
    public double TemperaturaReferencia { get; set; } = 20.0;

    /// <summary>
    /// Densidad que reporta el patrón másico, en kg/m³. Sólo se usa en la
    /// configuración masa contra volumen.
    /// </summary>
    public double DensidadPatron { get; set; } = 997.9;

    public List<PuntoCaudal> Puntos { get; set; } = new();

    /// <summary>
    /// Crea un servicio nuevo con la cantidad de puntos y repeticiones indicada.
    /// </summary>
    public static Servicio Nuevo(int puntos = 3, int repeticiones = 5)
    {
        var s = new Servicio();
        for (int i = 0; i < puntos; i++)
            s.Puntos.Add(CrearPunto(i + 1, repeticiones));
        return s;
    }

    public static PuntoCaudal CrearPunto(int numero, int repeticiones)
    {
        var p = new PuntoCaudal { Etiqueta = $"Qn{numero}" };
        for (int j = 0; j < repeticiones; j++)
            p.Repeticiones.Add(new Repeticion());
        return p;
    }
}
