using System.ComponentModel.DataAnnotations;

namespace ElectronicaLab.Infrastructure.Options;

/// <summary>Sección <c>Storage</c>: dónde viven la BD, secretos DPAPI, logs y correos de desarrollo. Ver ADR 0002.</summary>
public sealed class StorageOptions
{
    /// <summary>Nombre de la sección.</summary>
    public const string SectionName = "Storage";

    /// <summary>
    /// Carpeta de datos. Vacío = <c>%LOCALAPPDATA%\ElectronicaLab</c> (<c>Environment.SpecialFolder.LocalApplicationData</c>).
    /// Se admiten variables de entorno (<c>Environment.ExpandEnvironmentVariables</c>).
    /// </summary>
    public string DataDirectory { get; set; } = string.Empty;

    /// <summary>Nombre del archivo SQLite dentro de <see cref="DataDirectory"/>.</summary>
    [Required]
    public string DatabaseFileName { get; set; } = "electronicalab.db";
}

/// <summary>Sección <c>Fca3100</c>: conexión al contador Tektronix FCA3100 por VISA (ADR 0008).</summary>
public sealed class Fca3100Options
{
    /// <summary>Nombre de la sección.</summary>
    public const string SectionName = "Fca3100";

    /// <summary>
    /// <c>true</c> = usar el simulador SCPI en lugar de VISA (desarrollo sin equipo; la UI lo rotula "simulado").
    /// Por defecto <c>false</c>: siempre VISA real.
    /// </summary>
    public bool Simulate { get; set; }

    /// <summary>Tiempo máximo de cada comando o respuesta [ms].</summary>
    [Range(500, 60_000)]
    public int TimeoutMilliseconds { get; set; } = 3000;

    /// <summary>Intentos de conexión ante fallos de comunicación (espera creciente 0,5 s, 1 s, 2 s…).</summary>
    [Range(1, 10)]
    public int ConnectAttempts { get; set; } = 3;

    /// <summary>Tiempo con la compuerta abierta en la lectura de prueba de conteo [ms].</summary>
    [Range(10, 60_000)]
    public int TestGateMilliseconds { get; set; } = 1000;
}
