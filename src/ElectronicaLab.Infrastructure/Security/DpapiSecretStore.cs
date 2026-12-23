using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.Security;
using ElectronicaLab.Infrastructure.Storage;
using Microsoft.Extensions.Logging;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>
/// Secretos locales cifrados con DPAPI (<see cref="ProtectedData"/>, alcance CurrentUser, con entropía adicional por nombre)
/// en <c>secrets\&lt;nombre&gt;.bin</c>. Solo la misma cuenta de Windows en el mismo equipo puede descifrarlos.
/// </summary>
public sealed partial class DpapiSecretStore : ISecretStore, IDisposable
{
    /// <summary>Tamaño de las claves generadas [bytes].</summary>
    public const int KeySize = 32;

    private const string EntropyPrefix = "ElectronicaLab|secret|v1|";
    private const string FileExtension = ".bin";

    private readonly StoragePaths _paths;
    private readonly ILogger<DpapiSecretStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Crea el almacén.</summary>
    /// <param name="paths">Rutas de datos.</param>
    /// <param name="logger">Log técnico (nunca registra valores).</param>
    public DpapiSecretStore(StoragePaths paths, ILogger<DpapiSecretStore> logger)
    {
        _paths = paths;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task SetAsync(string name, string secret, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(secret);
        byte[] plain = Encoding.UTF8.GetBytes(secret);
        try
        {
            await WriteAsync(name, plain, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetAsync(string name, CancellationToken cancellationToken = default)
    {
        byte[]? plain = await ReadAsync(name, cancellationToken).ConfigureAwait(false);
        if (plain is null)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <inheritdoc />
    public async Task<byte[]> GetOrCreateKeyAsync(string name, CancellationToken cancellationToken = default)
    {
        string path = GetPath(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(path))
            {
                byte[] encrypted = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
                try
                {
                    return ProtectedData.Unprotect(encrypted, Entropy(name), DataProtectionScope.CurrentUser);
                }
                catch (CryptographicException ex)
                {
                    // No se regenera en silencio: rompería la cadena de auditoría y los códigos sin dejar rastro.
                    throw new InvalidOperationException($"No se pudo descifrar la clave «{name}». ¿Se copió la carpeta de datos desde otro usuario o equipo?", ex);
                }
            }

            byte[] key = RandomNumberGenerator.GetBytes(KeySize);
            await WriteUnlockedAsync(name, key, cancellationToken).ConfigureAwait(false);
            LogKeyCreated(name);
            return key;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string name, CancellationToken cancellationToken = default)
    {
        string path = GetPath(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            File.Delete(path);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private async Task<byte[]?> ReadAsync(string name, CancellationToken cancellationToken)
    {
        string path = GetPath(name);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] encrypted = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            try
            {
                return ProtectedData.Unprotect(encrypted, Entropy(name), DataProtectionScope.CurrentUser);
            }
            catch (CryptographicException ex)
            {
                LogUnreadableSecret(ex, name);
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteAsync(string name, byte[] plain, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await WriteUnlockedAsync(name, plain, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task WriteUnlockedAsync(string name, byte[] plain, CancellationToken cancellationToken)
    {
        string path = GetPath(name);
        Directory.CreateDirectory(_paths.SecretsDirectory);
        byte[] encrypted = ProtectedData.Protect(plain, Entropy(name), DataProtectionScope.CurrentUser);

        // Escritura atómica: un corte de luz no deja un secreto a medias.
        string temporaryPath = path + ".tmp";
        await File.WriteAllBytesAsync(temporaryPath, encrypted, cancellationToken).ConfigureAwait(false);
        File.Move(temporaryPath, path, overwrite: true);
    }

    private string GetPath(string name)
    {
        // Lista blanca de nombres: impide salir de la carpeta de secretos (path traversal).
        if (string.IsNullOrWhiteSpace(name) || !SecretNamePattern().IsMatch(name))
        {
            throw new ArgumentException("Nombre de secreto no válido.", nameof(name));
        }

        return Path.Combine(_paths.SecretsDirectory, name + FileExtension);
    }

    private static byte[] Entropy(string name) => Encoding.UTF8.GetBytes(EntropyPrefix + name);

    [GeneratedRegex("^[a-z0-9-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex SecretNamePattern();

    [LoggerMessage(Level = LogLevel.Information, Message = "Clave «{Name}» generada para esta instalación.")]
    private partial void LogKeyCreated(string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo descifrar el secreto «{Name}» (¿otro usuario de Windows?).")]
    private partial void LogUnreadableSecret(Exception exception, string name);
}
