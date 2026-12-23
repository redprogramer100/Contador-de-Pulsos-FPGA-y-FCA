using System.Security.Cryptography;
using System.Text;
using ElectronicaLab.Application.Security;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>
/// HMAC-SHA256 de códigos de restablecimiento y de recuperación con la clave por instalación ("pepper") guardada con DPAPI.
/// Un robo solo del archivo .db no permite probar los códigos sin conexión.
/// </summary>
public sealed class HmacCodeHasher : ICodeHasher
{
    private readonly ISecretStore _secretStore;
    private readonly object _sync = new();
    private byte[]? _key;

    /// <summary>Crea el hasher.</summary>
    /// <param name="secretStore">Almacén de secretos DPAPI.</param>
    public HmacCodeHasher(ISecretStore secretStore)
    {
        _secretStore = secretStore;
    }

    /// <inheritdoc />
    public string Hash(string code) => Convert.ToBase64String(ComputeMac(code));

    /// <inheritdoc />
    public bool Verify(string code, string codeHash)
    {
        byte[] actual = ComputeMac(code);
        byte[] expected;
        try
        {
            expected = Convert.FromBase64String(codeHash ?? string.Empty);
        }
        catch (FormatException)
        {
            return false;
        }

        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private byte[] ComputeMac(string? code)
    {
        byte[] data = Encoding.UTF8.GetBytes(CrockfordBase32.Normalize(code));
        return HMACSHA256.HashData(GetKey(), data);
    }

    /// <summary>
    /// Precarga la clave de forma asíncrona (la app lo hace al arrancar, cuando la instalación ya está configurada) para que
    /// <see cref="Hash"/> y <see cref="Verify"/> no tengan que esperar sincrónicamente a DPAPI (QA-022).
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Tarea.</returns>
    public async Task PreloadKeyAsync(CancellationToken cancellationToken = default)
    {
        byte[] key = await _secretStore.GetOrCreateKeyAsync(SecretNames.CodeHmacKey, cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            _key ??= key;
        }
    }

    private byte[] GetKey()
    {
        lock (_sync)
        {
            // Normalmente ya está precargada (PreloadKeyAsync). Si no (primer arranque), se carga una vez en un hilo del
            // pool: ICodeHasher es síncrono por contrato y así no se bloquea un posible contexto de sincronización de la UI.
            _key ??= Task.Run(() => _secretStore.GetOrCreateKeyAsync(SecretNames.CodeHmacKey)).GetAwaiter().GetResult();
            return _key;
        }
    }
}
