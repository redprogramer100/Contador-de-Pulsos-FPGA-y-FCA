using System.Text.Json;
using System.Text.Json.Serialization;
using ElectronicaLab.Calibration.Calculo;
using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Calibration.Persistencia;

/// <summary>
/// Biblioteca de patrones e instrumentos auxiliares del laboratorio.
/// Se guarda como un único archivo JSON editable desde la aplicación.
/// </summary>
public sealed class BibliotecaInstrumentos
{
    public int Version { get; set; } = 1;
    public List<PatronFlujo> Patrones { get; set; } = new();
    public List<InstrumentoAuxiliar> Auxiliares { get; set; } = new();

    /// <summary>Código del sensor de temperatura del patrón.</summary>
    public string CodigoTempPatron { get; set; } = "FL EA 01";
    public string CodigoTempIbp { get; set; } = "FL EA 03";
    public string CodigoPresionPatron { get; set; } = "FL EA 09";
    public string CodigoPresionIbp { get; set; } = "FL EA 07";
    public string CodigoEstacionTemperatura { get; set; } = "GV EA 08 T";
    public string CodigoEstacionHumedad { get; set; } = "GV EA 08 HR";
    public string CodigoEstacionPresion { get; set; } = "GV EA 08 P";

    public PatronFlujo? BuscarPatron(string codigo)
        => Patrones.FirstOrDefault(p => p.Codigo == codigo);

    public InstrumentoAuxiliar Auxiliar(string codigo)
        => Auxiliares.FirstOrDefault(a => a.Codigo == codigo) ?? new InstrumentoAuxiliar { Codigo = codigo };

    /// <summary>
    /// Arma el juego de instrumentos que necesita el motor de cálculo.
    /// </summary>
    public Instrumentacion Instrumentacion(string codigoPatron) => new()
    {
        Patron = BuscarPatron(codigoPatron) ?? Patrones.FirstOrDefault() ?? new PatronFlujo(),
        TempPatron = Auxiliar(CodigoTempPatron),
        TempIbp = Auxiliar(CodigoTempIbp),
        PresionPatron = Auxiliar(CodigoPresionPatron),
        PresionIbp = Auxiliar(CodigoPresionIbp),
        EstacionTemperatura = Auxiliar(CodigoEstacionTemperatura),
        EstacionHumedad = Auxiliar(CodigoEstacionHumedad),
        EstacionPresion = Auxiliar(CodigoEstacionPresion)
    };

    private static readonly JsonSerializerOptions Opciones = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public void Guardar(string ruta)
    {
        var dir = Path.GetDirectoryName(ruta);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(ruta, ATexto());
    }

    public static BibliotecaInstrumentos Cargar(string ruta)
    {
        if (!File.Exists(ruta))
            return PorDefecto();
        var texto = File.ReadAllText(ruta);
        return DesdeTexto(texto);
    }

    // Electrónica Lab (ADR 0010): serialización en memoria con el mismo formato que Guardar/Cargar, para que la app
    // escriba el archivo de forma atómica (temporal + reemplazo) y haga copias de trabajo sin repetir las opciones JSON.

    /// <summary>Texto JSON de la biblioteca, con el formato de <c>instrumentos.json</c>.</summary>
    public string ATexto() => JsonSerializer.Serialize(this, Opciones);

    /// <summary>Lee una biblioteca de su texto JSON (o la biblioteca por defecto si el texto es <c>null</c> en JSON).</summary>
    /// <exception cref="JsonException">Si el texto no es un JSON válido de la biblioteca.</exception>
    public static BibliotecaInstrumentos DesdeTexto(string texto)
        => JsonSerializer.Deserialize<BibliotecaInstrumentos>(texto, Opciones) ?? PorDefecto();

    /// <summary>Copia profunda (independiente del original).</summary>
    public BibliotecaInstrumentos Clonar() => DesdeTexto(ATexto());

    /// <summary>
    /// Biblioteca precargada con los patrones e instrumentos que declara la
    /// planilla DMIC-LFL-PE-01/F01 en su hoja 'Calibration Certificate'.
    /// Los datos deben revisarse y actualizarse cuando se recalibren los equipos.
    /// </summary>
    // Electrónica Lab (ADR 0010): CaudalEvaluacion explícito = CaudalPatron en todos los patrones. Confirmado por el
    // usuario: la celda B26 de la planilla (caudal con que se evalúa MFp) es el caudal del patrón.
    public static BibliotecaInstrumentos PorDefecto()
    {
        var b = new BibliotecaInstrumentos();

        b.Patrones.Add(new PatronFlujo
        {
            Codigo = "FL PR 03",
            Descripcion = "Medidor másico tipo Coriolis (modo masa)",
            Marca = "Endress+Hauser",
            Modelo = "PROMASS 83 F",
            NumeroSerie = "LA0AD202000",
            Certificado = "CNM-CC-730-132/2023",
            Origen = "CENAM, México",
            FechaCalibracion = new DateTime(2023, 7, 4),
            VigenciaAnios = 3,
            Resolucion = 0.01,
            Unidad = "kg",
            EsMasico = true,
            CaudalEvaluacion = CaudalEvaluacionMF.CaudalPatron,
            Coeficientes = new[] { 0.999158606259892, -4.85561906971104e-07, 4.07331847558873e-10, -9.01887014822592e-14 },
            IncertidumbreMF = 0.0003197248,
            IncertidumbreDensidad = 0.15
        });

        b.Patrones.Add(new PatronFlujo
        {
            Codigo = "FL PR 03 V",
            Descripcion = "Medidor másico tipo Coriolis (modo volumen)",
            Marca = "Endress+Hauser",
            Modelo = "PROMASS 83 F",
            NumeroSerie = "LA0AD202000",
            Certificado = "CNM-CC-710-117/2023",
            Origen = "CENAM, México",
            FechaCalibracion = new DateTime(2023, 7, 4),
            VigenciaAnios = 3,
            Resolucion = 0.01,
            Unidad = "L",
            EsMasico = false,
            CaudalEvaluacion = CaudalEvaluacionMF.CaudalPatron,
            Coeficientes = new[] { 0.999012198492973, -5.23536127258794e-07, 2.966106991500384e-10, -1.76821330757589e-13 },
            IncertidumbreMF = 0.0003795592
        });

        b.Patrones.Add(new PatronFlujo
        {
            Codigo = "FL PR 02",
            Descripcion = "Medidor electromagnético",
            Marca = "Krohne",
            Modelo = "OPTIFLUX IFC 110",
            Certificado = "LP-CI-FL-0008-2026",
            Origen = "IBMETRO, Bolivia",
            FechaCalibracion = new DateTime(2026, 1, 1),
            VigenciaAnios = 1,
            Unidad = "L",
            EsMasico = false,
            CaudalEvaluacion = CaudalEvaluacionMF.CaudalPatron,
            Coeficientes = new[] { 0.9949296817534797, -3.2346458321215113e-06, 2.4121420811479365e-09, -6.207219107767528e-13 },
            IncertidumbreMF = 0.0006955231197403591
        });

        b.Patrones.Add(new PatronFlujo
        {
            Codigo = "FL PT 01",
            Descripcion = "Medidor electromagnético",
            Marca = "Endress+Hauser",
            Modelo = "PROMAG 50 H",
            Certificado = "LP-CI-FL-0008-2026",
            Origen = "IBMETRO, Bolivia",
            FechaCalibracion = new DateTime(2026, 1, 1),
            VigenciaAnios = 1,
            Unidad = "L",
            EsMasico = false,
            CaudalEvaluacion = CaudalEvaluacionMF.CaudalPatron,
            Coeficientes = new[] { 0.9998051229477013, 5.245065036380682e-06, -5.619999980263495e-09, 1.4566684811666192e-12 },
            IncertidumbreMF = 0.0008010745455171769
        });

        b.Patrones.Add(new PatronFlujo
        {
            Codigo = "FL PT 04",
            Descripcion = "Medidor másico tipo Coriolis",
            Marca = "Endress+Hauser",
            Modelo = "PROMASS 300 H",
            Certificado = "LP-CIF-0030-2025",
            Origen = "IBMETRO, Bolivia",
            FechaCalibracion = new DateTime(2025, 1, 1),
            VigenciaAnios = 1,
            Unidad = "kg",
            EsMasico = true,
            CaudalEvaluacion = CaudalEvaluacionMF.CaudalPatron,
            Coeficientes = new[] { 0.9998898810896779, -5.151300504373265e-07, 2.0115425399463904e-09, -1.9805914296201468e-12 },
            IncertidumbreMF = 0.0007999200000000001,
            IncertidumbreDensidad = 0.35
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "FL EA 01",
            Descripcion = "Sensor de temperatura (patrón)",
            Marca = "Endress+Hauser",
            Modelo = "TR10-ABA1CASC4V000",
            NumeroSerie = "S804A814152",
            Certificado = "LP-CI-T-0194-2026",
            FechaCalibracion = new DateTime(2026, 4, 20),
            Resolucion = 0.01,
            Unidad = "°C",
            Puntos =
            {
                new(13.96,  0.04, 0.04), new(15.98,  0.02, 0.04),
                new(18.00,  0.00, 0.04), new(20.03, -0.03, 0.04),
                new(22.02, -0.02, 0.04), new(24.06, -0.06, 0.04),
                new(26.07, -0.07, 0.04), new(28.08, -0.08, 0.04)
            }
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "FL EA 03",
            Descripcion = "Sensor de temperatura (IBP)",
            Marca = "Endress+Hauser",
            Modelo = "TR10-ABA1CASC4V000",
            NumeroSerie = "S804AA14152",
            Certificado = "LP-CI-T-0195-2026",
            FechaCalibracion = new DateTime(2026, 4, 20),
            Resolucion = 0.01,
            Unidad = "°C",
            Puntos =
            {
                new(13.98,  0.02, 0.06), new(15.98,  0.02, 0.04),
                new(17.99,  0.01, 0.04), new(20.01, -0.01, 0.04),
                new(22.02, -0.02, 0.04), new(24.06, -0.06, 0.05),
                new(26.06, -0.06, 0.04), new(28.08, -0.08, 0.04)
            }
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "FL EA 09",
            Descripcion = "Sensor de presión (patrón)",
            Marca = "YOKOGAWA",
            Modelo = "EJA530E",
            NumeroSerie = "91W826578",
            Certificado = "LP-CI-P-0025-2026",
            FechaCalibracion = new DateTime(2026, 4, 8),
            Resolucion = 0.01,
            Unidad = "Pa",
            Puntos =
            {
                new( 20000, -0.879, 57.7), new( 40000, -1.16, 57.7),
                new( 60000, -1.27,  57.7), new( 80000, -1.33, 57.8),
                new(100000, -1.48,  57.8), new(120000, -1.68, 57.8),
                new(140000, -1.92,  57.8), new(160000, -2.15, 57.8),
                new(180000, -2.85,  57.8), new(200000, -3.14, 57.8)
            }
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "FL EA 07",
            Descripcion = "Sensor de presión (IBP)",
            Marca = "YOKOGAWA",
            Modelo = "EJA530E",
            NumeroSerie = "91V630462",
            Certificado = "LP-CI-P-0023-2026",
            FechaCalibracion = new DateTime(2026, 4, 1),
            Resolucion = 0.01,
            Unidad = "Pa",
            Puntos =
            {
                new( 20000, -0.98, 57.7), new( 40000, -1.16, 57.7),
                new( 60000, -1.27, 57.7), new( 80000, -1.34, 57.8),
                new(100000, -1.48, 57.8), new(120000, -1.69, 57.8),
                new(140000, -1.93, 57.8), new(160000, -2.15, 57.8),
                new(180000, -2.87, 57.8), new(200000, -3.15, 57.8)
            }
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "GV EA 08 T",
            Descripcion = "Estación climática, temperatura",
            Marca = "MRC",
            Modelo = "MHB-382SD",
            NumeroSerie = "Q651017",
            Certificado = "LP-CI-T-0052-2026",
            FechaCalibracion = new DateTime(2026, 1, 20),
            Resolucion = 0.1,
            Unidad = "°C",
            Puntos =
            {
                new(10.3, -0.3, 0.41), new(12.3, -0.3, 0.41), new(15.2, -0.2, 0.41),
                new(20.1, -0.1, 0.41), new(29.5,  0.5, 0.41), new(39.8,  0.2, 0.41)
            }
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "GV EA 08 HR",
            Descripcion = "Estación climática, humedad relativa",
            Marca = "MRC",
            Modelo = "MHB-382SD",
            NumeroSerie = "Q651017",
            Certificado = "LP-CI-H-0021-2026",
            FechaCalibracion = new DateTime(2026, 1, 20),
            Resolucion = 0.1,
            Unidad = "%HR",
            Puntos =
            {
                new(35.1, -4.4, 3.0), new(53.0, -2.6, 3.0),
                new(71.4, -1.9, 3.0), new(83.5, -3.9, 3.0)
            }
        });

        b.Auxiliares.Add(new InstrumentoAuxiliar
        {
            Codigo = "GV EA 08 P",
            Descripcion = "Estación climática, presión atmosférica",
            Marca = "MRC",
            Modelo = "MHB-382SD",
            NumeroSerie = "Q651017",
            Certificado = "LP-CI-P-0001-2026",
            FechaCalibracion = new DateTime(2026, 1, 13),
            Resolucion = 0.1,
            Unidad = "hPa",
            Puntos =
            {
                new( 550.28, -0.359, 0.1000), new( 600.38, -0.460, 0.0820),
                new( 650.43, -0.500, 0.1000), new( 700.58, -0.640, 0.0817),
                new( 750.65, -0.715, 0.0817), new( 800.75, -0.811, 0.0817),
                new( 850.75, -0.804, 0.0817), new( 900.80, -0.846, 0.0578),
                new( 950.83, -0.863, 0.1000), new(1000.80, -0.831, 0.0578)
            }
        });

        return b;
    }
}
