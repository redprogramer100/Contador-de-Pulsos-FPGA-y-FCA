using System.Security.Cryptography;
using System.Text;
using ElectronicaLab.Application.Security;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>
/// Clave HMAC de integridad de registros (<see cref="SecretNames.IntegrityHmacKey"/>, DPAPI) y cálculo/verificación de MAC
/// sobre campos canónicos (ADR 0007, QA-001). Cada uso lleva un "propósito" distinto para que un MAC válido de un tipo de
/// registro no sirva para otro.
/// </summary>
public sealed class IntegrityKeyProvider
{
    // Separador de campos que no aparece en textos normales; evita ambigüedades al concatenar.
    private const char FieldSeparator = '\u001F';

    private readonly ISecretStore _secretStore;
    private Task<byte[]>? _keyTask;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="secretStore">Almacén DPAPI.</param>
    public IntegrityKeyProvider(ISecretStore secretStore)
    {
        _secretStore = secretStore;
    }

    /// <summary>Calcula el MAC (Base64) de los campos para el propósito indicado.</summary>
    /// <param name="purpose">Propósito (p. ej. "user", "smtp").</param>
    /// <param name="fields">Campos en orden canónico.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>MAC en Base64.</returns>
    public async Task<string> ComputeAsync(string purpose, IEnumerable<string?> fields, CancellationToken cancellationToken = default)
    {
        byte[] key = await GetKeyAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToBase64String(Compute(key, purpose, fields));
    }

    /// <summary>Verifica en tiempo constante un MAC guardado.</summary>
    /// <param name="purpose">Propósito.</param>
    /// <param name="fields">Campos en orden canónico.</param>
    /// <param name="storedMac">MAC guardado (Base64).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns><c>true</c> si coincide.</returns>
    public async Task<bool> VerifyAsync(string purpose, IEnumerable<string?> fields, string? storedMac, CancellationToken cancellationToken = default)
    {
        byte[] key = await GetKeyAsync(cancellationToken).ConfigureAwait(false);
        byte[] expected = Compute(key, purpose, fields);
        byte[] stored;
        try
        {
            stored = Convert.FromBase64String(storedMac ?? string.Empty);
        }
        catch (FormatException)
        {
            return false;
        }

        return stored.Length == expected.Length && CryptographicOperations.FixedTimeEquals(stored, expected);
    }

    private static byte[] Compute(byte[] key, string purpose, IEnumerable<string?> fields)
    {
        string canonical = purpose + FieldSeparator + string.Join(FieldSeparator, fields.Select(field => field ?? string.Empty));
        return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
    }

    private async Task<byte[]> GetKeyAsync(CancellationToken cancellationToken)
    {
        // Una sola carga compartida; si falla (p. ej. DPAPI no disponible) se reintenta en la siguiente llamada.
        Task<byte[]> task = Volatile.Read(ref _keyTask)
            ?? Interlocked.CompareExchange(ref _keyTask, LoadKeyAsync(), null)
            ?? Volatile.Read(ref _keyTask)!;
        try
        {
            return await task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception) when (task.IsFaulted)
        {
            _ = Interlocked.CompareExchange(ref _keyTask, null, task);
            throw;
        }
    }

    private Task<byte[]> LoadKeyAsync() => _secretStore.GetOrCreateKeyAsync(SecretNames.IntegrityHmacKey, CancellationToken.None);
}
