using ElectronicaLab.Application.Measurement;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Domain.Measurement;
using ElectronicaLab.Infrastructure.Security;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Measurement;

/// <summary>
/// Factores K guardados en <c>calibration.json</c> (carpeta de datos), firmados con HMAC de integridad (QA-007, ADR 0007).
/// Un archivo editado fuera de la app se rechaza: la verificación de arranque bloquea la app y lo explica.
/// </summary>
public sealed partial class CalibrationFileStore : ICalibrationStore
{
    /// <summary>Propósito del MAC de <c>calibration.json</c>.</summary>
    public const string IntegrityPurpose = "calibration-v1";

    private readonly StoragePaths _paths;
    private readonly ProtectedJsonFile<CalibrationFileContent> _file;
    private readonly ILogger<CalibrationFileStore> _logger;

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="secretStore">Almacén DPAPI (clave de integridad).</param>
    /// <param name="logger">Log técnico.</param>
    public CalibrationFileStore(StoragePaths paths, ISecretStore secretStore, ILogger<CalibrationFileStore> logger)
    {
        _paths = paths;
        _file = new ProtectedJsonFile<CalibrationFileContent>(paths.CalibrationPath, IntegrityPurpose, new IntegrityKeyProvider(secretStore));
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<CalibrationRecord?> GetAsync(CancellationToken cancellationToken = default)
    {
        (ProtectedFileState state, CalibrationFileContent? content) = await _file.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (state is ProtectedFileState.Tampered or ProtectedFileState.Unreadable)
        {
            LogInvalid(state);
            return null;
        }

        if (content is null)
        {
            return null;
        }

        var factors = new CalibrationFactors(content.ReferencePulsesPerLiter, content.UnderTestPulsesPerLiter);
        try
        {
            factors.EnsureValid();
        }
        catch (ArgumentOutOfRangeException)
        {
            LogInvalid(ProtectedFileState.Tampered);
            return null;
        }

        return new CalibrationRecord(factors, content.ChangedUtc, content.ChangedBy);
    }

    /// <inheritdoc />
    public async Task SaveAsync(CalibrationRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        _paths.EnsureDataDirectory();
        var content = new CalibrationFileContent(
            record.Factors.ReferencePulsesPerLiter, record.Factors.UnderTestPulsesPerLiter, record.ChangedUtc, record.ChangedBy);
        await _file.WriteAsync(content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Estado de integridad del archivo (verificación de arranque).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Estado.</returns>
    public async Task<ProtectedFileState> GetIntegrityStateAsync(CancellationToken cancellationToken = default) =>
        (await _file.ReadAsync(cancellationToken).ConfigureAwait(false)).State;

    [LoggerMessage(Level = LogLevel.Error, Message = "calibration.json no es válido ({State}); se usan los factores de fábrica.")]
    private partial void LogInvalid(ProtectedFileState state);

    /// <summary>Contenido serializado.</summary>
    /// <param name="ReferencePulsesPerLiter">K del patrón.</param>
    /// <param name="UnderTestPulsesPerLiter">K del IBP.</param>
    /// <param name="ChangedUtc">Fecha del cambio.</param>
    /// <param name="ChangedBy">Usuario.</param>
    public sealed record CalibrationFileContent(double ReferencePulsesPerLiter, double UnderTestPulsesPerLiter, DateTimeOffset ChangedUtc, string ChangedBy);
}
