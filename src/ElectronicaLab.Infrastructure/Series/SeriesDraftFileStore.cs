using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Application.Series;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Series;

/// <summary>
/// Borrador de la calibración en <c>serie-borrador.json</c> (carpeta de datos). Es un autoguardado de trabajo, no un
/// registro; aun así nunca se sustituye sin copia un borrador que no se pudo leer. Las escrituras se serializan y se hacen
/// con archivo temporal volcado a disco (<c>Flush(true)</c>, <see cref="FileOptions.WriteThrough"/>) + renombrado, para no
/// dejar un archivo a medias si la app se cierra o se corta la luz mientras guarda (QA3-002).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Formatos: la versión 1 (sin campo <c>Version</c>, o con <c>Version</c> ≤ 1) era una sola serie
/// (<see cref="SeriesDocument"/>); la versión 2 (<see cref="CalibrationDocument.CurrentVersion"/>) es una lista de puntos de
/// caudal. Un borrador de la versión 1 se convierte al leerlo en una calibración con un único «Punto 1». Uno de una versión
/// más nueva que esta app no se carga (QA3-010).</item>
/// <item>Copia del formato 1: antes de guardar encima de un borrador del formato 1 se copia tal cual a
/// <see cref="LegacyBackupFileName"/> o, si ya existe una copia con otro contenido (de una migración anterior), a
/// <c>serie-borrador.v1-AAAAMMDD-HHMMSS.json</c> (hora UTC). No se repite si ya hay una copia idéntica (QA3-001).</item>
/// <item>Cuarentena: antes de guardar encima de un borrador dañado o de una versión más nueva se copia a
/// <c>respaldos\serie-borrador.danado-AAAAMMDD-HHMMSS-hash.json</c> o <c>respaldos\serie-borrador.version-nueva-…</c>
/// (una sola vez por contenido; no se rota). Si la copia no se puede hacer, no se escribe (QA3-002).</item>
/// <item>Copias automáticas: <see cref="OpenAsync"/> (al abrir la app) y <see cref="BackUpAsync"/> (al empezar un punto
/// nuevo) copian el borrador a <c>respaldos\serie-borrador-AAAAMMDD-HHMMSS-mmm.json</c> (hora UTC, nombre único) y se
/// conservan las <see cref="ISeriesDraftStore.MaxBackups"/> más recientes. No se repite una copia idéntica a la última.</item>
/// </list>
/// Las rutas son fijas dentro de la carpeta de datos (no dependen de datos del usuario).
/// </remarks>
public sealed partial class SeriesDraftFileStore : ISeriesDraftStore, IDisposable
{
    /// <summary>Nombre del archivo del borrador.</summary>
    public const string FileName = "serie-borrador.json";

    /// <summary>Copia intacta del borrador de la versión 1, hecha la primera vez que se migra.</summary>
    public const string LegacyBackupFileName = "serie-borrador.v1.json";

    /// <summary>Prefijo de las copias del formato 1 con fecha (cuando <see cref="LegacyBackupFileName"/> ya tiene otro contenido).</summary>
    public const string LegacyDatedBackupPrefix = "serie-borrador.v1-";

    /// <summary>Prefijo de las copias automáticas en la carpeta de respaldos.</summary>
    public const string BackupPrefix = "serie-borrador-";

    /// <summary>Prefijo de la copia de cuarentena de un borrador dañado.</summary>
    public const string UnreadablePrefix = "serie-borrador.danado-";

    /// <summary>Prefijo de la copia de cuarentena de un borrador de una versión más nueva de la app.</summary>
    public const string NewerVersionPrefix = "serie-borrador.version-nueva-";

    private const string JsonExtension = ".json";
    private const string TemporaryExtension = ".tmp";
    private const string BackupTimestampFormat = "yyyyMMdd-HHmmss-fff";
    private const string CopyTimestampFormat = "yyyyMMdd-HHmmss";
    private const int HashCharacters = 8;
    private const int MaxUniqueNameAttempts = 100;
    private const int WriteBufferSize = 4096;

    /// <summary>Versión más alta que todavía es el formato 1 (QA3-010: 0, negativas y 1 son formato 1).</summary>
    private const int LastVersion1 = 1;

    /// <summary>Nombre de la densidad por fila en los borradores más antiguos de la versión 1.</summary>
    private const string LegacyRowDensityProperty = "ReferenceDensity";

    private const string VersionProperty = nameof(CalibrationDocument.Version);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly StoragePaths _paths;
    private readonly ILogger<SeriesDraftFileStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    // Huella del último archivo escrito por este almacén: si sigue igual, no hace falta volver a inspeccionarlo antes de
    // sustituirlo (el autoguardado se hace con cada tecla de los datos manuales).
    private (long Length, DateTime LastWriteUtc)? _lastWrite;

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="logger">Log técnico.</param>
    /// <param name="timeProvider">Reloj (nombres de las copias); por defecto el del sistema.</param>
    public SeriesDraftFileStore(StoragePaths paths, ILogger<SeriesDraftFileStore> logger, TimeProvider? timeProvider = null)
    {
        _paths = paths;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Qué hay en el archivo del borrador.</summary>
    private enum DraftKind
    {
        /// <summary>Formato actual y válido.</summary>
        Current,

        /// <summary>Formato 1 válido (se migra al leerlo).</summary>
        Version1,

        /// <summary>No es JSON, está truncado o sus datos no son válidos.</summary>
        Unreadable,

        /// <summary>Versión más nueva que esta app.</summary>
        NewerVersion,
    }

    /// <summary>Ruta del archivo.</summary>
    public string FilePath => Path.Combine(_paths.DataDirectory, FileName);

    /// <summary>Ruta de la copia del borrador de la versión 1.</summary>
    public string LegacyBackupPath => Path.Combine(_paths.DataDirectory, LegacyBackupFileName);

    /// <summary>Carpeta de las copias automáticas y de cuarentena (la misma que usa la biblioteca de instrumentos).</summary>
    public string BackupDirectory => Path.Combine(_paths.DataDirectory, InstrumentLibraryLoadCheck.BackupFolderName);

    /// <inheritdoc />
    public async Task<CalibrationDocument?> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            byte[]? bytes = await TryReadCurrentAsync(cancellationToken).ConfigureAwait(false);
            return bytes is null ? null : Inspect(bytes).Draft;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<SeriesDraftOpenResult> OpenAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            byte[]? bytes = await TryReadCurrentAsync(cancellationToken).ConfigureAwait(false);
            if (bytes is null)
            {
                return File.Exists(FilePath)
                    ? new SeriesDraftOpenResult(SeriesDraftOpenStatus.Unreadable, null, null)
                    : SeriesDraftOpenResult.None;
            }

            (DraftKind kind, CalibrationDocument? draft) = Inspect(bytes);
            try
            {
                return kind switch
                {
                    DraftKind.Current or DraftKind.Version1 => new SeriesDraftOpenResult(SeriesDraftOpenStatus.Loaded, draft, CreateBackup(bytes)),
                    DraftKind.NewerVersion => new SeriesDraftOpenResult(SeriesDraftOpenStatus.NewerVersion, null, Quarantine(bytes, kind)),
                    _ => new SeriesDraftOpenResult(SeriesDraftOpenStatus.Unreadable, null, Quarantine(bytes, kind)),
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Sin copia se puede seguir: el borrador no se toca al abrir y SaveAsync no lo sustituirá sin su copia.
                LogCopyFailed(ex);
                SeriesDraftOpenStatus status = kind switch
                {
                    DraftKind.Current or DraftKind.Version1 => SeriesDraftOpenStatus.Loaded,
                    DraftKind.NewerVersion => SeriesDraftOpenStatus.NewerVersion,
                    _ => SeriesDraftOpenStatus.Unreadable,
                };
                return new SeriesDraftOpenResult(status, draft, null);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task SaveAsync(CalibrationDocument calibration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        byte[] content = JsonSerializer.SerializeToUtf8Bytes(calibration with { Version = CalibrationDocument.CurrentVersion }, JsonOptions);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string temporary = FilePath + TemporaryExtension;
        try
        {
            _paths.EnsureDataDirectory();
            await ProtectExistingDraftAsync(cancellationToken).ConfigureAwait(false);
            await WriteDurablyAsync(temporary, content, FileMode.Create, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, FilePath, overwrite: true);
            var written = new FileInfo(FilePath);
            _lastWrite = (written.Length, written.LastWriteTimeUtc);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<string?> BackUpAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return null;
            }

            byte[] bytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
            return CreateBackup(bytes);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            File.Delete(FilePath);
            _lastWrite = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    /// <summary>Contenido del borrador, o <c>null</c> si no existe o no se puede leer (se registra).</summary>
    private async Task<byte[]?> TryReadCurrentAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath))
        {
            return null;
        }

        try
        {
            return await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogInvalid(ex);
            return null;
        }
    }

    /// <summary>Clasifica el contenido y, si es utilizable, lo devuelve convertido al formato actual. Nunca lanza.</summary>
    private (DraftKind Kind, CalibrationDocument? Draft) Inspect(byte[] bytes)
    {
        try
        {
            if (JsonNode.Parse(WithoutBom(bytes)) is not JsonObject document)
            {
                LogInvalid(null);
                return (DraftKind.Unreadable, null);
            }

            (DraftKind Kind, CalibrationDocument? Draft) read = document[VersionProperty] switch
            {
                null => (DraftKind.Version1, MigrateVersion1(document)),
                JsonValue value when value.TryGetValue(out int version) => version switch
                {
                    <= LastVersion1 => (DraftKind.Version1, MigrateVersion1(document)),
                    CalibrationDocument.CurrentVersion => (DraftKind.Current, document.Deserialize<CalibrationDocument>(JsonOptions)),
                    _ => (DraftKind.NewerVersion, LogNewerVersion(version)),
                },
                _ => (DraftKind.Unreadable, null),
            };

            if (read.Kind is DraftKind.NewerVersion or DraftKind.Unreadable)
            {
                return (read.Kind, null);
            }

            if (!IsUsable(read.Draft))
            {
                LogInvalid(null);
                return (DraftKind.Unreadable, null);
            }

            return (read.Kind, Normalize(read.Draft!));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            LogInvalid(ex);
            return (DraftKind.Unreadable, null);
        }
    }

    /// <summary>
    /// Antes de sustituir el borrador que hay en disco: si es del formato 1 se conserva una copia intacta; si está dañado o
    /// es de una versión más nueva, se copia a cuarentena. Si la copia no se puede hacer, se lanza la excepción de E/S y no
    /// se escribe nada (el ViewModel lo registra y sigue midiendo).
    /// </summary>
    private async Task ProtectExistingDraftAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(FilePath) || IsLastWrite())
        {
            return;
        }

        byte[] bytes = await File.ReadAllBytesAsync(FilePath, cancellationToken).ConfigureAwait(false);
        DraftKind kind = Inspect(bytes).Kind;
        if (kind == DraftKind.Version1)
        {
            KeepVersion1Copy(bytes);
        }
        else if (kind != DraftKind.Current)
        {
            Quarantine(bytes, kind);
        }
    }

    private bool IsLastWrite()
    {
        if (_lastWrite is not { } last)
        {
            return false;
        }

        var current = new FileInfo(FilePath);
        return current.Length == last.Length && current.LastWriteTimeUtc == last.LastWriteUtc;
    }

    /// <summary>Copia del formato 1 en la carpeta de datos (QA3-001): no sobrescribe una copia distinta ni repite una igual.</summary>
    private void KeepVersion1Copy(byte[] bytes)
    {
        IEnumerable<string> existing = Directory.EnumerateFiles(_paths.DataDirectory, LegacyDatedBackupPrefix + "*" + JsonExtension).Prepend(LegacyBackupPath);
        if (existing.Any(path => File.Exists(path) && SameContent(path, bytes)))
        {
            return;
        }

        string name = File.Exists(LegacyBackupPath) || Directory.Exists(LegacyBackupPath)
            ? UniqueName(_paths.DataDirectory, LegacyDatedBackupPrefix + Stamp(CopyTimestampFormat))
            : LegacyBackupFileName;
        WriteNew(Path.Combine(_paths.DataDirectory, name), bytes);
        LogLegacyBackedUp(name);
    }

    /// <summary>Copia de cuarentena (una sola vez por contenido; el nombre lleva parte del SHA-256). Devuelve su nombre.</summary>
    private string Quarantine(byte[] bytes, DraftKind kind)
    {
        string hash = Hash(bytes);
        Directory.CreateDirectory(BackupDirectory);
        string? existing = Directory.EnumerateFiles(BackupDirectory, "serie-borrador.*-" + hash + JsonExtension)
            .Select(Path.GetFileName)
            .FirstOrDefault(name => name is not null && (name.StartsWith(UnreadablePrefix, StringComparison.Ordinal) || name.StartsWith(NewerVersionPrefix, StringComparison.Ordinal)));
        if (existing is not null)
        {
            return existing;
        }

        string prefix = kind == DraftKind.NewerVersion ? NewerVersionPrefix : UnreadablePrefix;
        string name = UniqueName(BackupDirectory, $"{prefix}{Stamp(CopyTimestampFormat)}-{hash}");
        WriteNew(Path.Combine(BackupDirectory, name), bytes);
        LogQuarantined(name);
        return name;
    }

    /// <summary>Copia automática con fecha (si no es idéntica a la última) y rotación. Devuelve el nombre de la copia.</summary>
    private string CreateBackup(byte[] bytes)
    {
        Directory.CreateDirectory(BackupDirectory);
        List<string> backups = BackupNamesNewestFirst();
        if (backups.Count > 0 && SameContent(Path.Combine(BackupDirectory, backups[0]), bytes))
        {
            return backups[0];
        }

        string name = UniqueName(BackupDirectory, BackupPrefix + Stamp(BackupTimestampFormat));
        WriteNew(Path.Combine(BackupDirectory, name), bytes);
        LogBackedUp(name);
        RotateBackups();
        return name;
    }

    private void RotateBackups()
    {
        foreach (string name in BackupNamesNewestFirst().Skip(ISeriesDraftStore.MaxBackups))
        {
            string path = Path.Combine(BackupDirectory, name);
            try
            {
                // Una copia traída de un USB o CD puede ser de solo lectura: se le quita el atributo para poder rotarla.
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogRotationFailed(ex);
            }
        }
    }

    /// <summary>
    /// Copias automáticas de la más reciente a la más antigua. Se ordenan por fecha y por el número que se añade cuando dos
    /// copias caen en el mismo milisegundo (el orden alfabético pondría «…-123-2.json» antes que «…-123.json»).
    /// </summary>
    private List<string> BackupNamesNewestFirst()
    {
        if (!Directory.Exists(BackupDirectory))
        {
            return [];
        }

        return Directory.EnumerateFiles(BackupDirectory, BackupPrefix + "*" + JsonExtension)
            .Select(path => Path.GetFileName(path))
            .Select(name => (Name: name, Match: BackupNamePattern().Match(name)))
            .Where(candidate => candidate.Match.Success)
            .OrderByDescending(candidate => candidate.Match.Groups["stamp"].Value, StringComparer.Ordinal)
            .ThenByDescending(candidate => candidate.Match.Groups["n"].Success ? int.Parse(candidate.Match.Groups["n"].Value, CultureInfo.InvariantCulture) : 1)
            .Select(candidate => candidate.Name)
            .ToList();
    }

    private string Stamp(string format) => _timeProvider.GetUtcNow().ToString(format, CultureInfo.InvariantCulture);

    private static string UniqueName(string directory, string stem)
    {
        for (int attempt = 1; attempt <= MaxUniqueNameAttempts; attempt++)
        {
            string name = attempt == 1 ? stem + JsonExtension : string.Create(CultureInfo.InvariantCulture, $"{stem}-{attempt}{JsonExtension}");
            string path = Path.Combine(directory, name);
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return name;
            }
        }

        throw new IOException("No hay un nombre libre para la copia del borrador.");
    }

    private static bool SameContent(string path, byte[] bytes)
    {
        var info = new FileInfo(path);
        return info.Exists && info.Length == bytes.Length && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);
    }

    private static string Hash(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes))[..HashCharacters].ToLowerInvariant();

    private static ReadOnlySpan<byte> WithoutBom(byte[] bytes)
    {
        // Un editor de texto puede haber guardado el archivo con BOM: el analizador de JSON no lo admite.
        ReadOnlySpan<byte> bom = [0xEF, 0xBB, 0xBF];
        return bytes.AsSpan().StartsWith(bom) ? bytes.AsSpan(bom.Length) : bytes;
    }

    /// <summary>Crea un archivo nuevo (falla si existe) y lo vuelca a disco antes de cerrarlo.</summary>
    private static void WriteNew(string path, byte[] bytes)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, WriteBufferSize, FileOptions.WriteThrough);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private static async Task WriteDurablyAsync(string path, byte[] bytes, FileMode mode, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, mode, FileAccess.Write, FileShare.None, WriteBufferSize, FileOptions.WriteThrough | FileOptions.Asynchronous);
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);

        // Sin esto, tras un corte de luz NTFS puede dejar el archivo ya renombrado vacío o a medias (QA3-002).
        stream.Flush(flushToDisk: true);
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRotationFailed(ex);
        }
    }

    private CalibrationDocument? LogNewerVersion(int version)
    {
        LogUnsupportedVersion(version);
        return null;
    }

    /// <summary>Formato 1: una sola serie → calibración con un único punto (con la compatibilidad de densidad por fila).</summary>
    private static CalibrationDocument? MigrateVersion1(JsonObject document)
    {
        SeriesDocument? series = document.Deserialize<SeriesDocument>(JsonOptions);
        if (series?.Settings is null || series.Rows is null)
        {
            return null;
        }

        series = series with { ReferenceDensity = series.ReferenceDensity ?? LegacyRowDensity(document) };
        return CalibrationDocument.FromSeries(series);
    }

    private static bool IsUsable(CalibrationDocument? draft)
    {
        if (draft?.Settings is null || draft.Points is null || draft.Points.Count == 0 || draft.Points.Count > CalibrationDocument.MaxPoints)
        {
            return false;
        }

        SeriesSettings settings = draft.Settings;
        bool settingsValid = IsPositive(settings.ReferenceKFactor) && IsPositive(settings.UnderTestKFactor) && IsPositive(settings.GateSeconds)
            && Enum.IsDefined(settings.Method);
        return settingsValid && draft.Points.All(IsUsable);
    }

    private static bool IsUsable(FlowPointDocument? point) =>
        point?.Rows is not null && point.Rows.Count > 0 && point.Rows.Count <= SeriesSettingsValidator.MaxRowCount
        && point.Rows.All(row => row is not null && Enum.IsDefined(row.Status) && (row.Status != SeriesRowStatus.Completed || row.Computed is not null));

    private static bool IsPositive(double value) => double.IsFinite(value) && value > 0;

    /// <summary>
    /// Compatibilidad con los borradores más antiguos, que guardaban la densidad del patrón en cada fila: se toma la primera
    /// densidad válida. Es un único dato del punto (celda <c>'Protocol RP'!G21</c> de la planilla).
    /// </summary>
    /// <param name="root">JSON del borrador.</param>
    /// <returns>Densidad [kg/m³] o <c>null</c>.</returns>
    private static double? LegacyRowDensity(JsonObject root)
    {
        if (root[nameof(SeriesDocument.Rows)] is not JsonArray rows)
        {
            return null;
        }

        foreach (JsonNode? row in rows)
        {
            if (row?[LegacyRowDensityProperty] is JsonValue value && value.TryGetValue(out double density) && SeriesCompletionValidator.IsValidDensity(density))
            {
                return density;
            }
        }

        return null;
    }

    private static CalibrationDocument Normalize(CalibrationDocument draft) => draft with
    {
        Version = CalibrationDocument.CurrentVersion,
        Points = draft.Points.Select(point => point with { Rows = NormalizeRows(point.Rows) }).ToList(),
    };

    // Una fila que quedó "midiendo" o inválida al cerrarse la app no tiene datos fiables: vuelve a estar pendiente.
    private static List<SeriesRow> NormalizeRows(IReadOnlyList<SeriesRow> rows) => rows
        .Select((row, index) => row.Status is SeriesRowStatus.Running or SeriesRowStatus.Invalid
            ? row with { Number = index + 1, Status = SeriesRowStatus.Pending, Computed = null, Note = null }
            : row with { Number = index + 1 })
        .ToList();

    [GeneratedRegex(@"^serie-borrador-(?<stamp>\d{8}-\d{6}-\d{3})(-(?<n>\d{1,3}))?\.json$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BackupNamePattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "El borrador de la serie no es válido; se ignora.")]
    private partial void LogInvalid(Exception? exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "El borrador de la serie es de una versión más nueva ({Version}); se ignora sin modificarlo.")]
    private partial void LogUnsupportedVersion(int version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Borrador del formato 1 copiado como {Name} antes de guardarlo con el formato de varios puntos.")]
    private partial void LogLegacyBackedUp(string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Copia de cuarentena del borrador que no se pudo abrir: {Name}.")]
    private partial void LogQuarantined(string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Copia automática del borrador: {Name}.")]
    private partial void LogBackedUp(string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "No se pudo hacer la copia del borrador en la carpeta de respaldos.")]
    private partial void LogCopyFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron borrar copias antiguas o temporales del borrador.")]
    private partial void LogRotationFailed(Exception exception);
}
