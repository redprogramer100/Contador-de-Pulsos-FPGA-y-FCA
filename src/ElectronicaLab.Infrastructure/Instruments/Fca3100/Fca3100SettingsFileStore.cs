using System.Text.Json;
using System.Text.Json.Serialization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Instruments.Fca3100;

/// <summary>
/// Configuración del FCA3100 en <c>fca3100.json</c> (carpeta de datos). No es un dato de seguridad: si el archivo falta o
/// no es válido se usan los valores por defecto y se registra un aviso. Se valida al leer (rangos del equipo).
/// </summary>
public sealed partial class Fca3100SettingsFileStore : IFca3100SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly StoragePaths _paths;
    private readonly ILogger<Fca3100SettingsFileStore> _logger;

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="logger">Log técnico.</param>
    public Fca3100SettingsFileStore(StoragePaths paths, ILogger<Fca3100SettingsFileStore> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <summary>Ruta del archivo.</summary>
    public string FilePath => Path.Combine(_paths.DataDirectory, "fca3100.json");

    /// <inheritdoc />
    public async Task<Fca3100Settings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return Fca3100Settings.Default;
        }

        try
        {
            await using FileStream stream = File.OpenRead(FilePath);
            Fca3100Settings? settings = await JsonSerializer.DeserializeAsync<Fca3100Settings>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (settings?.ChannelA is null || settings.ChannelB is null)
            {
                LogInvalid(null);
                return Fca3100Settings.Default;
            }

            // QA4-001: un LastResource que no sea USB ::INSTR (p. ej. ASRL11::INSTR o COM11, la CNC) se descarta; el resto
            // de la configuración se conserva.
            if (settings.LastResource is not null && !VisaResourcePolicy.IsAllowed(settings.LastResource))
            {
                LogForbiddenResourceDiscarded();
                settings = settings with { LastResource = null };
            }

            if (!Fca3100SettingsValidator.Validate(settings).IsValid)
            {
                LogInvalid(null);
                return Fca3100Settings.Default;
            }

            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LogInvalid(ex);
            return Fca3100Settings.Default;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(Fca3100Settings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _paths.EnsureDataDirectory();
        string temporary = FilePath + ".tmp";
        await using (FileStream stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, FilePath, overwrite: true);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "fca3100.json no es válido; se usa la configuración por defecto.")]
    private partial void LogInvalid(Exception? exception);

    // Sin el texto del recurso en el log (viene de un archivo editable y no aporta al diagnóstico).
    [LoggerMessage(Level = LogLevel.Warning, Message = "fca3100.json traía un último recurso VISA que no es USB ::INSTR; se descartó (solo ese campo).")]
    private partial void LogForbiddenResourceDiscarded();
}
