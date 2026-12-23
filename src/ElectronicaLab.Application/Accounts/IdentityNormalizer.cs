namespace ElectronicaLab.Application.Accounts;

/// <summary>Normalización única de usuario y correo para búsquedas e índices únicos.</summary>
public static class IdentityNormalizer
{
    /// <summary>Normaliza un nombre de usuario (Trim + mayúsculas invariantes).</summary>
    /// <param name="userName">Usuario escrito.</param>
    /// <returns>Nombre normalizado; cadena vacía si es <c>null</c>.</returns>
    public static string NormalizeUserName(string? userName) => (userName ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>Normaliza un correo (Trim + mayúsculas invariantes).</summary>
    /// <param name="email">Correo escrito.</param>
    /// <returns>Correo normalizado; cadena vacía si es <c>null</c>.</returns>
    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToUpperInvariant();
}
