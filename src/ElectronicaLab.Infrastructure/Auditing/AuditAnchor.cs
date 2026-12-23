using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ElectronicaLab.Infrastructure.Auditing;

/// <summary>
/// Ancla de la cadena de auditoría: Id y hash de la última entrada escrita, firmados con HMAC (clave de auditoría).
/// Se guarda en el almacén DPAPI, fuera de la BD, para detectar el borrado de las últimas entradas (QA-003).
/// </summary>
/// <param name="LastId">Id de la última entrada.</param>
/// <param name="LastHash">Hash de la última entrada.</param>
public sealed record AuditAnchor(long LastId, string LastHash)
{
    private const char Separator = '|';
    private const string Version = "v1";
    private const int PartCount = 4;

    /// <summary>Serializa y firma el ancla.</summary>
    /// <param name="key">Clave HMAC de auditoría.</param>
    /// <param name="lastId">Último Id.</param>
    /// <param name="lastHash">Último hash.</param>
    /// <returns>Texto a guardar.</returns>
    public static string Create(byte[] key, long lastId, string lastHash)
    {
        string payload = string.Join(Separator, Version, lastId.ToString(CultureInfo.InvariantCulture), lastHash);
        return payload + Separator + Sign(key, payload);
    }

    /// <summary>Lee y verifica el ancla.</summary>
    /// <param name="key">Clave HMAC de auditoría.</param>
    /// <param name="text">Texto guardado (o <c>null</c>).</param>
    /// <returns>Ancla válida, o <c>null</c> si falta o no es auténtica.</returns>
    public static AuditAnchor? TryParse(byte[] key, string? text)
    {
        string[] parts = (text ?? string.Empty).Split(Separator);
        if (parts.Length != PartCount || !string.Equals(parts[0], Version, StringComparison.Ordinal)
            || !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long lastId))
        {
            return null;
        }

        string payload = string.Join(Separator, parts[0], parts[1], parts[2]);
        byte[] expected = Encoding.ASCII.GetBytes(Sign(key, payload));
        byte[] actual = Encoding.ASCII.GetBytes(parts[3]);
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual)
            ? new AuditAnchor(lastId, parts[2])
            : null;
    }

    private static string Sign(byte[] key, string payload) =>
        Convert.ToBase64String(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes("audit-anchor" + Separator + payload)));
}
