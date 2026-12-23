using System.Text.Json;
using System.Text.Json.Serialization;
using ElectronicaLab.Calibration.Modelo;

namespace ElectronicaLab.Calibration.Persistencia;

/// <summary>
/// Lectura y escritura de servicios de calibración en archivos JSON.
/// Cada servicio es un archivo independiente, portable y versionable.
/// </summary>
public static class RepositorioServicio
{
    public const string Extension = ".flujocal.json";

    private static readonly JsonSerializerOptions Opciones = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static void Guardar(Servicio servicio, string ruta)
    {
        var dir = Path.GetDirectoryName(ruta);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(ruta, JsonSerializer.Serialize(servicio, Opciones));
    }

    public static Servicio Cargar(string ruta)
    {
        var texto = File.ReadAllText(ruta);
        var servicio = JsonSerializer.Deserialize<Servicio>(texto, Opciones)
                       ?? throw new InvalidDataException("El archivo no contiene un servicio válido.");
        return servicio;
    }
}
