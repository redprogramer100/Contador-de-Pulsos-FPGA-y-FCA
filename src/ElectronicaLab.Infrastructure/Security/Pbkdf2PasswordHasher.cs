using System.Globalization;
using System.Security.Cryptography;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Security;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>
/// Hash de contraseñas PBKDF2-HMAC-SHA256 con sal aleatoria y formato versionado
/// <c>PBKDF2-SHA256$v1$&lt;iteraciones&gt;$&lt;sal Base64&gt;$&lt;hash Base64&gt;</c> (ADR 0002).
/// Comparación en tiempo constante con <see cref="CryptographicOperations.FixedTimeEquals"/>.
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    /// <summary>Identificador del algoritmo en el formato.</summary>
    public const string AlgorithmId = "PBKDF2-SHA256";

    /// <summary>Versión del formato.</summary>
    public const string FormatVersion = "v1";

    /// <summary>Tamaño de la sal [bytes].</summary>
    public const int SaltSize = 16;

    /// <summary>Tamaño del hash [bytes].</summary>
    public const int HashSize = 32;

    /// <summary>Máximo de iteraciones aceptado al verificar (evita que un hash manipulado congele la app).</summary>
    public const int MaxAcceptedIterations = 10_000_000;

    private const char Separator = '$';
    private const int FormatParts = 5;

    // Sal fija solo para la verificación ficticia: no protege nada, solo iguala el coste.
    private static readonly byte[] DummySalt = new byte[SaltSize];
    private static readonly byte[] DummyExpected = new byte[HashSize];

    private readonly int _iterations;

    /// <summary>Crea el hasher.</summary>
    /// <param name="options">Opciones de seguridad (iteraciones).</param>
    public Pbkdf2PasswordHasher(IOptions<SecurityOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _iterations = options.Value.Pbkdf2Iterations;
        ArgumentOutOfRangeException.ThrowIfLessThan(_iterations, 1);
    }

    /// <inheritdoc />
    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, _iterations, HashAlgorithmName.SHA256, HashSize);
        return string.Join(
            Separator,
            AlgorithmId,
            FormatVersion,
            _iterations.ToString(CultureInfo.InvariantCulture),
            Convert.ToBase64String(salt),
            Convert.ToBase64String(hash));
    }

    /// <inheritdoc />
    public PasswordVerificationResult Verify(string passwordHash, string password)
    {
        if (string.IsNullOrEmpty(passwordHash) || password is null)
        {
            return PasswordVerificationResult.Failed;
        }

        if (!TryParse(passwordHash, out int iterations, out byte[] salt, out byte[] expected))
        {
            return PasswordVerificationResult.Failed;
        }

        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected))
        {
            return PasswordVerificationResult.Failed;
        }

        return iterations < _iterations || expected.Length != HashSize
            ? PasswordVerificationResult.SuccessRehashNeeded
            : PasswordVerificationResult.Success;
    }

    /// <inheritdoc />
    public void VerifyDummy(string password)
    {
        byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password ?? string.Empty, DummySalt, _iterations, HashAlgorithmName.SHA256, HashSize);

        // El resultado se descarta; la comparación mantiene el mismo trabajo que una verificación real.
        _ = CryptographicOperations.FixedTimeEquals(actual, DummyExpected);
    }

    private static bool TryParse(string passwordHash, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];
        string[] parts = passwordHash.Split(Separator);
        if (parts.Length != FormatParts
            || !string.Equals(parts[0], AlgorithmId, StringComparison.Ordinal)
            || !string.Equals(parts[1], FormatVersion, StringComparison.Ordinal)
            || !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out iterations)
            || iterations < 1
            || iterations > MaxAcceptedIterations)
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[3]);
            hash = Convert.FromBase64String(parts[4]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length >= SaltSize && hash.Length >= HashSize;
    }
}
