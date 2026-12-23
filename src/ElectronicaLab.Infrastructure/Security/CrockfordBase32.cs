using System.Text;

namespace ElectronicaLab.Infrastructure.Security;

/// <summary>
/// Codificación Base32 de Crockford: sin I, L, O ni U para evitar confusiones al copiar a mano
/// (los códigos de recuperación se escriben en papel).
/// </summary>
public static class CrockfordBase32
{
    /// <summary>Alfabeto de 32 símbolos.</summary>
    public const string Alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private const int BitsPerSymbol = 5;
    private const int SymbolMask = 0x1F;
    private const int BitsPerByte = 8;

    /// <summary>Codifica bytes en Base32 Crockford (sin relleno).</summary>
    /// <param name="data">Datos.</param>
    /// <returns>Texto en mayúsculas.</returns>
    public static string Encode(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder((data.Length * BitsPerByte + BitsPerSymbol - 1) / BitsPerSymbol);
        int buffer = 0;
        int bitsInBuffer = 0;
        foreach (byte value in data)
        {
            buffer = (buffer << BitsPerByte) | value;
            bitsInBuffer += BitsPerByte;
            while (bitsInBuffer >= BitsPerSymbol)
            {
                bitsInBuffer -= BitsPerSymbol;
                builder.Append(Alphabet[(buffer >> bitsInBuffer) & SymbolMask]);
            }
        }

        if (bitsInBuffer > 0)
        {
            builder.Append(Alphabet[(buffer << (BitsPerSymbol - bitsInBuffer)) & SymbolMask]);
        }

        return builder.ToString();
    }

    /// <summary>Normaliza lo que escribe el usuario: quita espacios y guiones, pasa a mayúsculas y corrige O→0 e I/L→1.</summary>
    /// <param name="input">Texto escrito.</param>
    /// <returns>Texto normalizado.</returns>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(input.Length);
        foreach (char raw in input)
        {
            if (char.IsWhiteSpace(raw) || raw == '-')
            {
                continue;
            }

            char upper = char.ToUpperInvariant(raw);
            builder.Append(upper switch
            {
                'O' => '0',
                'I' or 'L' => '1',
                _ => upper,
            });
        }

        return builder.ToString();
    }
}
