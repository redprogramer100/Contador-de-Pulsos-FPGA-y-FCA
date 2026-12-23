using System.Text.Json;
using System.Text.Json.Serialization;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Instruments.Fpga;

/// <summary>
/// Configuración del contador FPGA en <c>fpga.json</c> (carpeta de datos, como <c>fca3100.json</c>). Si el archivo falta o
/// no es válido se usan los valores por defecto y se registra un aviso. Un último puerto prohibido (COM11) se descarta al
/// leer y no se puede guardar.
/// </summary>
public sealed partial class FpgaCounterSettingsFileStore : IFpgaCounterSettingsStore
{
    /// <summary>Nombre del archivo.</summary>
    public const string FileName = "fpga.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly StoragePaths _paths;
    private readonly ILogger<FpgaCounterSettingsFileStore> _logger;

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="logger">Log técnico.</param>
    public FpgaCounterSettingsFileStore(StoragePaths paths, ILogger<FpgaCounterSettingsFileStore> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <summary>Ruta del archivo.</summary>
    public string FilePath => Path.Combine(_paths.DataDirectory, FileName);

    /// <inheritdoc />
    public async Task<FpgaCounterSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(FilePath))
        {
            return FpgaCounterSettings.Default;
        }

        try
        {
            await using FileStream stream = File.OpenRead(FilePath);
            FpgaCounterSettings? settings = await JsonSerializer.DeserializeAsync<FpgaCounterSettings>(stream, JsonOptions, cancellationToken).ConfigureAwait(false);
            if (settings?.Reference is null || settings.UnderTest is null)
            {
                LogInvalid(null);
                return FpgaCounterSettings.Default;
            }

            if (settings.LastPortName is not null && ForbiddenSerialPorts.IsForbidden(settings.LastPortName))
            {
                LogForbiddenPortDiscarded();
                settings = settings with { LastPortName = null };
            }

            if (!FpgaCounterSettingsValidator.Validate(settings).IsValid)
            {
                LogInvalid(null);
                return FpgaCounterSettings.Default;
            }

            return settings;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LogInvalid(ex);
            return FpgaCounterSettings.Default;
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(FpgaCounterSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        FpgaSettingsValidationResult validation = FpgaCounterSettingsValidator.Validate(settings);
        if (!validation.IsValid)
        {
            throw new ArgumentException(string.Join(" ", validation.Errors), nameof(settings));
        }

        _paths.EnsureDataDirectory();
        string temporary = FilePath + ".tmp";
        await using (FileStream stream = File.Create(temporary))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temporary, FilePath, overwrite: true);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "fpga.json no es válido; se usa la configuración por defecto.")]
    private partial void LogInvalid(Exception? exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "fpga.json tenía como último puerto uno prohibido (CNC); se descarta.")]
    private partial void LogForbiddenPortDiscarded();
}
