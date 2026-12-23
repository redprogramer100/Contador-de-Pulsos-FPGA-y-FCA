using System.Text.Json;
using ElectronicaLab.Infrastructure.Security;

namespace ElectronicaLab.Infrastructure.Storage;

/// <summary>Estado de un archivo de configuración protegido.</summary>
public enum ProtectedFileState
{
    /// <summary>No existe (no configurado).</summary>
    Missing,

    /// <summary>Existe y su MAC es correcto.</summary>
    Valid,

    /// <summary>Existe pero fue modificado fuera de la app, está dañado o es de otra instalación.</summary>
    Tampered,

    /// <summary>No se pudo leer (bloqueado por otro proceso o sin permisos).</summary>
    Unreadable,
}

/// <summary>
/// Archivo JSON firmado con HMAC de integridad (ADR 0007, QA-001): <c>{ "Payload": "&lt;json&gt;", "Mac": "…" }</c>.
/// El MAC cubre el texto exacto del contenido; cualquier edición externa hace que se rechace.
/// </summary>
/// <typeparam name="T">Tipo del contenido.</typeparam>
public sealed class ProtectedJsonFile<T>
    where T : class
{
    private readonly string _path;
    private readonly string _purpose;
    private readonly IntegrityKeyProvider _integrity;

    /// <summary>Crea el acceso al archivo.</summary>
    /// <param name="path">Ruta absoluta.</param>
    /// <param name="purpose">Propósito del MAC (distinto por archivo).</param>
    /// <param name="integrity">Clave de integridad.</param>
    public ProtectedJsonFile(string path, string purpose, IntegrityKeyProvider integrity)
    {
        _path = path;
        _purpose = purpose;
        _integrity = integrity;
    }

    /// <summary>Lee y verifica el archivo. Nunca lanza por errores de E/S ni por contenido inválido.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Estado y contenido (solo si es válido).</returns>
    public async Task<(ProtectedFileState State, T? Value)> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_path))
        {
            return (ProtectedFileState.Missing, null);
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(_path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (ProtectedFileState.Unreadable, null);
        }

        try
        {
            Envelope? envelope = JsonSerializer.Deserialize<Envelope>(text);
            if (envelope?.Payload is null
                || !await _integrity.VerifyAsync(_purpose, [envelope.Payload], envelope.Mac, cancellationToken).ConfigureAwait(false))
            {
                return (ProtectedFileState.Tampered, null);
            }

            T? value = JsonSerializer.Deserialize<T>(envelope.Payload);
            return value is null ? (ProtectedFileState.Tampered, null) : (ProtectedFileState.Valid, value);
        }
        catch (JsonException)
        {
            return (ProtectedFileState.Tampered, null);
        }
    }

    /// <summary>Firma y guarda el contenido con escritura atómica.</summary>
    /// <param name="value">Contenido.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    public async Task WriteAsync(T value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        string payload = JsonSerializer.Serialize(value);
        string mac = await _integrity.ComputeAsync(_purpose, [payload], cancellationToken).ConfigureAwait(false);
        string text = JsonSerializer.Serialize(new Envelope(payload, mac), EnvelopeOptions);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporaryPath = _path + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, text, cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, _path, overwrite: true);
    }

    private static readonly JsonSerializerOptions EnvelopeOptions = new() { WriteIndented = true };

    private sealed record Envelope(string? Payload, string? Mac);
}
