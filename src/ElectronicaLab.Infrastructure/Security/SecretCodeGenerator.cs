using System.Globalization;
using System.Security.Cryptography;
using ElectronicaLab.Application.Security;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>Generador de secretos con <see cref="RandomNumberGenerator"/> (nunca <c>System.Random</c>).</summary>
public sealed class SecretCodeGenerator : ISecretCodeGenerator
{
    /// <summary>Mínimo de dígitos de un código numérico.</summary>
    public const int MinNumericDigits = 6;

    /// <summary>Máximo de dígitos de un código numérico.</summary>
    public const int MaxNumericDigits = 8;

    /// <summary>Bytes aleatorios por código de recuperación (80 bits = 16 símbolos Base32).</summary>
    public const int RecoveryCodeBytes = 10;

    /// <summary>Símbolos por grupo en códigos de recuperación y contraseñas temporales.</summary>
    public const int GroupSize = 4;

    /// <summary>Cantidad máxima de códigos de recuperación por solicitud.</summary>
    public const int MaxRecoveryCodes = 32;

    /// <inheritdoc />
    public string GenerateNumericCode(int digits)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(digits, MinNumericDigits);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(digits, MaxNumericDigits);
        int exclusiveMax = (int)Math.Pow(10, digits);

        // GetInt32 descarta valores fuera de rango internamente: distribución uniforme sin sesgo de módulo.
        int value = RandomNumberGenerator.GetInt32(0, exclusiveMax);
        return value.ToString("D" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> GenerateRecoveryCodes(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxRecoveryCodes);
        var codes = new List<string>(count);
        while (codes.Count < count)
        {
            string code = Group(CrockfordBase32.Encode(RandomNumberGenerator.GetBytes(RecoveryCodeBytes)));
            if (!codes.Contains(code, StringComparer.Ordinal))
            {
                codes.Add(code);
            }
        }

        return codes;
    }

    /// <inheritdoc />
    public string GenerateTemporaryPassword()
    {
        // 16 símbolos Crockford = 80 bits; con guiones queda "XXXX-XXXX-XXXX-XXXX" (fácil de dictar en persona).
        return Group(CrockfordBase32.Encode(RandomNumberGenerator.GetBytes(RecoveryCodeBytes)));
    }

    private static string Group(string symbols) =>
        string.Join('-', Enumerable.Range(0, symbols.Length / GroupSize).Select(index => symbols.Substring(index * GroupSize, GroupSize)));
}
