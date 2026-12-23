using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.InstrumentLibrary;
using ElectronicaLab.Calibration.Persistencia;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Series;

/// <summary>
/// Biblioteca de instrumentos en <c>instrumentos.json</c> de la carpeta de datos, con el formato de FlujoCal (se puede
/// copiar el archivo de una app a otra; ADR 0010).
/// <list type="bullet">
/// <item>Lectura: se sanea con <see cref="InstrumentLibraryLoadCheck"/>. Si el archivo no es válido se copia una vez a la
/// carpeta <c>respaldos</c> como <c>instrumentos.invalido-AAAAMMDD-HHMMSS-hash.json</c> (cuarentena, no se rota), el
/// original NO se toca y se devuelve la biblioteca de fábrica con el aviso (QA2-001).</item>
/// <item>Escritura atómica: temporal con nombre único en la misma carpeta + reemplazo. Antes se copia el archivo actual a
/// <c>respaldos\instrumentos-AAAAMMDD-HHMMSS-mmm.json</c> (hora UTC, nombre único, con un <c>.info</c> que dice quién lo
/// sustituyó) y se conservan las <see cref="IInstrumentLibraryStore.MaxBackups"/> más recientes. Un respaldo antiguo de
/// solo lectura o una carpeta con el nombre del antiguo <c>.bak</c> ya no bloquean el guardado, y el temporal se borra
/// siempre (QA2-007). Las copias que sobran se apartan en <c>respaldos\por-borrar</c> y solo se borran cuando el servicio
/// confirma el guardado (<see cref="CommitAsync"/>) tras auditarlo; si lo deshace, vuelven a su sitio (QA2-014).</item>
/// </list>
/// Las rutas son fijas dentro de la carpeta de datos; los identificadores de copia se comprueban con una expresión
/// regular antes de usarlos, así que no hay <i>path traversal</i>.
/// </summary>
public sealed partial class InstrumentLibraryFileStore : IInstrumentLibraryStore, IDisposable
{
    /// <summary>Nombre del archivo de la biblioteca.</summary>
    public const string FileName = "instrumentos.json";

    /// <summary>Extensión del archivo con los datos de una copia de respaldo (quién y cuándo).</summary>
    public const string BackupInfoExtension = ".info";

    /// <summary>Subcarpeta de <c>respaldos</c> donde se apartan las copias sobrantes hasta confirmar el guardado.</summary>
    public const string HeldFolderName = "por-borrar";

    private const string TemporaryExtension = ".tmp";
    private const string BackupPrefix = "instrumentos-";
    private const string QuarantinePrefix = "instrumentos.invalido-";
    private const string BackupTimestampFormat = "yyyyMMdd-HHmmss-fff";
    private const string QuarantineTimestampFormat = "yyyyMMdd-HHmmss";
    private const int QuarantineHashCharacters = 8;
    private const int MaxReplacedByLength = 100;
    private const int MaxUniqueNameAttempts = 100;

    private static readonly UTF8Encoding _utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly StoragePaths _paths;
    private readonly ILogger<InstrumentLibraryFileStore> _logger;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="logger">Log técnico.</param>
    /// <param name="timeProvider">Reloj (nombres de las copias); por defecto el del sistema.</param>
    public InstrumentLibraryFileStore(StoragePaths paths, ILogger<InstrumentLibraryFileStore> logger, TimeProvider? timeProvider = null)
    {
        _paths = paths;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Ruta del archivo (fija dentro de la carpeta de datos: no depende de datos del usuario).</summary>
    public string FilePath => Path.Combine(_paths.DataDirectory, FileName);

    /// <summary>Carpeta de las copias de respaldo y de cuarentena.</summary>
    public string BackupDirectory => Path.Combine(_paths.DataDirectory, InstrumentLibraryLoadCheck.BackupFolderName);

    /// <summary>Ruta del antiguo respaldo único (<c>instrumentos.json.bak</c>, versiones anteriores); ya no se escribe.</summary>
    public string LegacyBackupPath => FilePath + ".bak";

    /// <inheritdoc />
    public async Task<InstrumentLibraryLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(FilePath))
            {
                return Directory.Exists(FilePath)
                    ? Invalid("En la carpeta de datos hay una carpeta llamada instrumentos.json en lugar del archivo.", quarantine: null)
                    : InstrumentLibraryLoadResult.Missing();
            }

            InstrumentLibraryParseResult parsed;
            try
            {
                parsed = await ReadAndParseAsync(FilePath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogUnreadable(ex);
                return Invalid("No se pudo leer el archivo (puede estar abierto en otro programa o sin permiso de lectura).", quarantine: null);
            }

            if (parsed.Library is { } library)
            {
                if (parsed.Corrections.Count > 0)
                {
                    LogCorrected(parsed.Corrections.Count);
                }

                return new InstrumentLibraryLoadResult(library, InstrumentLibraryOrigin.File, parsed.Corrections);
            }

            string? quarantine = TryQuarantine();
            LogInvalid(quarantine ?? "-");
            return new InstrumentLibraryLoadResult(BibliotecaInstrumentos.PorDefecto(), InstrumentLibraryOrigin.DefaultsBecauseInvalid, parsed.FatalProblems, quarantine);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<InstrumentLibraryWriteReceipt> SaveAsync(BibliotecaInstrumentos library, string replacedBy, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(library);
        byte[] content = _utf8.GetBytes(library.ATexto());
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string temporary = Path.Combine(_paths.DataDirectory, $"{FileName}.{Guid.NewGuid():N}{TemporaryExtension}");
        try
        {
            _paths.EnsureDataDirectory();
            DeleteStaleTemporaries();
            PurgeHeldBackups(names: null);
            bool previousExisted = File.Exists(FilePath);
            string? backupId = null;
            if (previousExisted)
            {
                await EnsureInvalidFileIsQuarantinedAsync(cancellationToken).ConfigureAwait(false);
                backupId = CreateBackup(replacedBy);
            }

            await WriteTemporaryAsync(temporary, content, cancellationToken).ConfigureAwait(false);
            try
            {
                ReplaceWith(temporary, previousExisted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                DeleteBackup(backupId);
                throw new InstrumentLibraryStorageException(
                    "No se pudo escribir el archivo de instrumentos (puede estar abierto en otro programa, ser de solo lectura o no haber espacio). Los datos anteriores siguen intactos.",
                    ex);
            }

            List<string> held = HoldExcessBackups();
            LogSaved(backupId ?? "-");
            return new InstrumentLibraryWriteReceipt(previousExisted, backupId, held);
        }
        finally
        {
            TryDelete(temporary);
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task RevertAsync(InstrumentLibraryWriteReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string temporary = Path.Combine(_paths.DataDirectory, $"{FileName}.{Guid.NewGuid():N}{TemporaryExtension}");
        try
        {
            if (!receipt.PreviousExisted)
            {
                File.Delete(FilePath);
                ReleaseHeldBackups(receipt.HeldBackupIds);
                return;
            }

            string backup = ResolveBackupPath(receipt.BackupId ?? string.Empty);
            File.Copy(backup, temporary, overwrite: false);
            File.SetAttributes(temporary, FileAttributes.Normal);
            File.Replace(temporary, FilePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            DeleteBackup(receipt.BackupId);
            ReleaseHeldBackups(receipt.HeldBackupIds);
            LogReverted();
        }
        finally
        {
            TryDelete(temporary);
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task CommitAsync(InstrumentLibraryWriteReceipt receipt, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            PurgeHeldBackups(receipt.HeldBackupIds ?? []);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<InstrumentLibraryBackupInfo>> ListBackupsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(BackupDirectory))
            {
                return [];
            }

            var backups = new List<InstrumentLibraryBackupInfo>();
            foreach (string name in BackupNames().OrderDescending(StringComparer.Ordinal))
            {
                backups.Add(await ReadBackupInfoAsync(name, cancellationToken).ConfigureAwait(false));
            }

            return backups;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<InstrumentLibraryParseResult> LoadBackupAsync(string backupId, CancellationToken cancellationToken = default)
    {
        string path = ResolveBackupPath(backupId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("La copia de respaldo ya no existe.");
            }

            return await ReadAndParseAsync(path, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private static InstrumentLibraryLoadResult Invalid(string problem, string? quarantine) =>
        new(BibliotecaInstrumentos.PorDefecto(), InstrumentLibraryOrigin.DefaultsBecauseInvalid, [problem], quarantine);

    private static async Task<InstrumentLibraryParseResult> ReadAndParseAsync(string path, CancellationToken cancellationToken)
    {
        long length = new FileInfo(path).Length;
        if (length > InstrumentLibraryLoadCheck.MaxFileBytes)
        {
            return new InstrumentLibraryParseResult(
                null,
                [string.Create(CultureInfo.CurrentCulture, $"El archivo ocupa {length / 1024:N0} KB y el máximo admitido es {InstrumentLibraryLoadCheck.MaxFileBytes / 1024:N0} KB.")],
                []);
        }

        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        string text;
        try
        {
            // FlujoCal o un editor de texto pueden haber escrito la marca BOM: se salta, como hacía File.ReadAllText.
            ReadOnlySpan<byte> bom = [0xEF, 0xBB, 0xBF];
            text = _utf8.GetString(bytes.AsSpan(bytes.AsSpan().StartsWith(bom) ? bom.Length : 0));
        }
        catch (DecoderFallbackException)
        {
            return new InstrumentLibraryParseResult(null, ["El archivo no es texto UTF-8 (puede estar dañado o no ser una biblioteca)."], []);
        }

        return InstrumentLibraryLoadCheck.Parse(text);
    }

    /// <summary>
    /// Copia el archivo actual a la carpeta de respaldos como cuarentena, una sola vez por contenido (el nombre lleva parte
    /// del SHA-256). Devuelve el nombre de la copia o <c>null</c> si no se pudo hacer.
    /// </summary>
    private string? TryQuarantine()
    {
        try
        {
            string hash;
            using (FileStream stream = File.OpenRead(FilePath))
            {
                hash = Convert.ToHexString(SHA256.HashData(stream))[..QuarantineHashCharacters].ToLowerInvariant();
            }

            Directory.CreateDirectory(BackupDirectory);
            string? existing = Directory.EnumerateFiles(BackupDirectory, QuarantinePrefix + "*-" + hash + ".json")
                .Select(Path.GetFileName)
                .FirstOrDefault();
            if (existing is not null)
            {
                return existing;
            }

            string stamp = _timeProvider.GetUtcNow().ToString(QuarantineTimestampFormat, CultureInfo.InvariantCulture);
            string name = $"{QuarantinePrefix}{stamp}-{hash}.json";
            File.Copy(FilePath, Path.Combine(BackupDirectory, name), overwrite: false);
            LogQuarantined(name);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogQuarantineFailed(ex);
            return null;
        }
    }

    /// <summary>
    /// Antes de sustituir el archivo actual: si no es válido debe tener su copia de cuarentena (que no se rota). Si no se
    /// puede leer o copiar, no se sobrescribe nada (QA2-001).
    /// </summary>
    private async Task EnsureInvalidFileIsQuarantinedAsync(CancellationToken cancellationToken)
    {
        InstrumentLibraryParseResult current;
        try
        {
            current = await ReadAndParseAsync(FilePath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstrumentLibraryStorageException(
                "No se pudo leer el archivo de instrumentos actual para guardar una copia antes de sustituirlo (puede estar abierto en otro programa). No se guardó nada.",
                ex);
        }

        if (!current.IsUsable && TryQuarantine() is null)
        {
            throw new InstrumentLibraryStorageException(
                $"El archivo de instrumentos actual no es válido y no se pudo copiar a la carpeta «{InstrumentLibraryLoadCheck.BackupFolderName}», así que no se sobrescribió. Comprueba que se pueda escribir en la carpeta de datos.");
        }
    }

    private string CreateBackup(string replacedBy)
    {
        try
        {
            Directory.CreateDirectory(BackupDirectory);
            DateTimeOffset now = _timeProvider.GetUtcNow();
            string name = UniqueBackupName(now);
            File.Copy(FilePath, Path.Combine(BackupDirectory, name), overwrite: false);
            WriteBackupInfo(name, now, replacedBy);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InstrumentLibraryStorageException(
                $"No se pudo hacer la copia de respaldo de la biblioteca en la carpeta «{InstrumentLibraryLoadCheck.BackupFolderName}» de los datos de la aplicación, así que no se guardó nada. Comprueba que esa carpeta se pueda crear y escribir.",
                ex);
        }
    }

    private string UniqueBackupName(DateTimeOffset now)
    {
        string stem = BackupPrefix + now.ToString(BackupTimestampFormat, CultureInfo.InvariantCulture);
        for (int attempt = 1; attempt <= MaxUniqueNameAttempts; attempt++)
        {
            string name = attempt == 1 ? stem + ".json" : string.Create(CultureInfo.InvariantCulture, $"{stem}-{attempt}.json");
            string path = Path.Combine(BackupDirectory, name);
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                return name;
            }
        }

        throw new IOException("No hay un nombre libre para la copia de respaldo.");
    }

    private void WriteBackupInfo(string name, DateTimeOffset createdUtc, string replacedBy)
    {
        string user = (replacedBy ?? string.Empty).Trim();
        var info = new BackupInfoFile(user.Length > MaxReplacedByLength ? user[..MaxReplacedByLength] : user, createdUtc);
        try
        {
            File.WriteAllText(InfoPath(name), JsonSerializer.Serialize(info), _utf8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sin el .info la copia sigue siendo útil: la fecha sale del nombre y el usuario se muestra como desconocido.
            LogBackupInfoFailed(ex);
        }
    }

    private async Task<InstrumentLibraryBackupInfo> ReadBackupInfoAsync(string name, CancellationToken cancellationToken)
    {
        string path = Path.Combine(BackupDirectory, name);
        long size = new FileInfo(path).Length;
        DateTimeOffset created = ParseBackupTimestamp(name);
        string? replacedBy = null;
        try
        {
            if (File.Exists(InfoPath(name)))
            {
                string json = await File.ReadAllTextAsync(InfoPath(name), _utf8, cancellationToken).ConfigureAwait(false);
                if (JsonSerializer.Deserialize<BackupInfoFile>(json) is { } info)
                {
                    replacedBy = string.IsNullOrWhiteSpace(info.ReplacedBy) ? null : info.ReplacedBy;
                    created = info.CreatedUtc;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or DecoderFallbackException)
        {
            LogBackupInfoFailed(ex);
        }

        return new InstrumentLibraryBackupInfo(name, created, replacedBy, size);
    }

    private static DateTimeOffset ParseBackupTimestamp(string name)
    {
        string stamp = name.Substring(BackupPrefix.Length, BackupTimestampFormat.Length);
        return DateTime.TryParseExact(stamp, BackupTimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime utc)
            ? new DateTimeOffset(utc, TimeSpan.Zero)
            : DateTimeOffset.MinValue;
    }

    private IEnumerable<string> BackupNames() =>
        Directory.EnumerateFiles(BackupDirectory)
            .Select(path => Path.GetFileName(path))
            .Where(name => BackupNamePattern().IsMatch(name));

    /// <summary>Ruta de una copia a partir de su identificador; rechaza cualquier cosa que no sea un nombre de copia.</summary>
    private string ResolveBackupPath(string backupId)
    {
        if (string.IsNullOrEmpty(backupId) || !BackupNamePattern().IsMatch(backupId))
        {
            throw new FileNotFoundException("La copia de respaldo no existe.");
        }

        return Path.Combine(BackupDirectory, backupId);
    }

    private string InfoPath(string backupName) => Path.Combine(BackupDirectory, Path.GetFileNameWithoutExtension(backupName) + BackupInfoExtension);

    /// <summary>Carpeta donde se apartan las copias que sobran hasta que el guardado se confirma o se deshace (QA2-014).</summary>
    private string HeldDirectory => Path.Combine(BackupDirectory, HeldFolderName);

    /// <summary>
    /// Aparta (mueve a <see cref="HeldFolderName"/>) las copias que sobran de <see cref="IInstrumentLibraryStore.MaxBackups"/>
    /// en lugar de borrarlas: si la auditoría falla, <see cref="RevertAsync"/> las devuelve y no se pierde ninguna.
    /// </summary>
    /// <returns>Copias apartadas.</returns>
    private List<string> HoldExcessBackups()
    {
        var held = new List<string>();
        try
        {
            List<string> excess = BackupNames().OrderDescending(StringComparer.Ordinal).Skip(IInstrumentLibraryStore.MaxBackups).ToList();
            if (excess.Count > 0)
            {
                Directory.CreateDirectory(HeldDirectory);
            }

            foreach (string name in excess)
            {
                MoveBackup(name, BackupDirectory, HeldDirectory);
                held.Add(name);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRotationFailed(ex);
        }

        return held;
    }

    /// <summary>Devuelve a la carpeta de respaldos las copias apartadas por un guardado que se deshizo.</summary>
    private void ReleaseHeldBackups(IReadOnlyList<string>? names)
    {
        foreach (string name in names ?? [])
        {
            try
            {
                if (BackupNamePattern().IsMatch(name))
                {
                    MoveBackup(name, HeldDirectory, BackupDirectory);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogRotationFailed(ex);
            }
        }
    }

    /// <summary>Borra las copias apartadas indicadas, o todas si <paramref name="names"/> es <c>null</c> (restos de un cierre).</summary>
    private void PurgeHeldBackups(IReadOnlyList<string>? names)
    {
        if (!Directory.Exists(HeldDirectory))
        {
            return;
        }

        try
        {
            List<string> paths = names is null
                ? Directory.EnumerateFiles(HeldDirectory).ToList()
                : names.Where(name => BackupNamePattern().IsMatch(name))
                    .SelectMany(name => new[] { Path.Combine(HeldDirectory, name), Path.Combine(HeldDirectory, Path.GetFileNameWithoutExtension(name) + BackupInfoExtension) })
                    .ToList();
            foreach (string path in paths.Where(File.Exists))
            {
                // Una copia traída de un USB o CD puede ser de solo lectura: se le quita el atributo para poder borrarla.
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRotationFailed(ex);
        }
    }

    private static void MoveBackup(string name, string fromDirectory, string toDirectory)
    {
        string info = Path.GetFileNameWithoutExtension(name) + BackupInfoExtension;
        File.Move(Path.Combine(fromDirectory, name), Path.Combine(toDirectory, name), overwrite: true);
        if (File.Exists(Path.Combine(fromDirectory, info)))
        {
            File.Move(Path.Combine(fromDirectory, info), Path.Combine(toDirectory, info), overwrite: true);
        }
    }

    private void DeleteBackup(string? name)
    {
        if (name is null)
        {
            return;
        }

        foreach (string path in new[] { Path.Combine(BackupDirectory, name), InfoPath(name) })
        {
            try
            {
                if (File.Exists(path))
                {
                    // Una copia traída de un USB o CD puede ser de solo lectura: se le quita el atributo para poder rotarla.
                    File.SetAttributes(path, FileAttributes.Normal);
                    File.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogRotationFailed(ex);
            }
        }
    }

    private static async Task WriteTemporaryAsync(string temporary, byte[] content, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.WriteThrough);
        await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private void ReplaceWith(string temporary, bool previousExisted)
    {
        if (previousExisted)
        {
            // Reemplazo atómico en NTFS. Sin archivo de respaldo de File.Replace: la copia ya está en «respaldos».
            File.Replace(temporary, FilePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(temporary, FilePath);
        }
    }

    /// <summary>Borra temporales que dejó un cierre a mitad de guardado (incluido el nombre fijo de versiones anteriores).</summary>
    private void DeleteStaleTemporaries()
    {
        try
        {
            TryDelete(FilePath + TemporaryExtension);
            foreach (string path in Directory.EnumerateFiles(_paths.DataDirectory, FileName + ".*" + TemporaryExtension))
            {
                TryDelete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogRotationFailed(ex);
        }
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
            LogTemporaryNotDeleted(ex);
        }
    }

    [GeneratedRegex(@"^instrumentos-\d{8}-\d{6}-\d{3}(-\d{1,3})?\.json$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex BackupNamePattern();

    [LoggerMessage(Level = LogLevel.Warning, Message = "instrumentos.json no es válido; se usa la biblioteca por defecto (copia de cuarentena: {Quarantine}).")]
    private partial void LogInvalid(string quarantine);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer instrumentos.json; se usa la biblioteca por defecto.")]
    private partial void LogUnreadable(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "instrumentos.json tenía {Count} dato(s) dañado(s) que se corrigieron en memoria.")]
    private partial void LogCorrected(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Copia de cuarentena del instrumentos.json no válido: {Name}.")]
    private partial void LogQuarantined(string name);

    [LoggerMessage(Level = LogLevel.Error, Message = "No se pudo hacer la copia de cuarentena del instrumentos.json no válido.")]
    private partial void LogQuarantineFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "instrumentos.json guardado (copia del anterior: {Backup}).")]
    private partial void LogSaved(string backup);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Se deshizo el último guardado de instrumentos.json.")]
    private partial void LogReverted();

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron escribir o leer los datos de una copia de respaldo de la biblioteca.")]
    private partial void LogBackupInfoFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudieron borrar copias de respaldo antiguas o temporales de la biblioteca.")]
    private partial void LogRotationFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo borrar un archivo temporal de la biblioteca.")]
    private partial void LogTemporaryNotDeleted(Exception exception);

    /// <summary>Contenido del <c>.info</c> de una copia de respaldo.</summary>
    /// <param name="ReplacedBy">Usuario cuyo guardado sustituyó el contenido copiado.</param>
    /// <param name="CreatedUtc">Momento de la copia.</param>
    private sealed record BackupInfoFile(string? ReplacedBy, DateTimeOffset CreatedUtc);
}
