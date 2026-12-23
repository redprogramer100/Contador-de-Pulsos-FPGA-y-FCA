using System.Reflection;
using ElectronicaLab.Application.Options;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Security;

/// <summary>
/// Política de contraseñas según NIST SP 800-63B: longitud mínima configurable (≥ 10), máximo 128,
/// no estar en la lista de contraseñas comunes (recurso embebido) y no contener el usuario ni el correo.
/// No impone reglas de composición ("una mayúscula y un símbolo") porque empujan a contraseñas previsibles.
/// </summary>
public sealed class PasswordPolicy : IPasswordPolicy
{
    /// <summary>Longitud máxima admitida (evita ataques de denegación de servicio con PBKDF2).</summary>
    public const int MaxPasswordLength = 128;

    /// <summary>Longitud mínima de la parte local del correo o del usuario para considerarla "contenida" en la contraseña.</summary>
    private const int MinIdentityFragmentLength = 3;

    private const string CommonPasswordsResource = "ElectronicaLab.Application.Security.Resources.common-passwords.txt";

    private static readonly Lazy<HashSet<string>> CommonPasswords = new(LoadCommonPasswords);

    private readonly SecurityOptions _options;

    /// <summary>Crea la política.</summary>
    /// <param name="options">Opciones de seguridad (longitud mínima).</param>
    public PasswordPolicy(IOptions<SecurityOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    /// <inheritdoc />
    public PasswordPolicyResult Validate(string password, string? userName, string? email)
    {
        string candidate = password ?? string.Empty;
        var errors = new List<string>();

        // Se cuentan elementos de texto (no unidades UTF-16) para que un emoji cuente como un carácter.
        int length = new System.Globalization.StringInfo(candidate).LengthInTextElements;
        if (length < _options.MinPasswordLength)
        {
            errors.Add($"La contraseña debe tener al menos {_options.MinPasswordLength} caracteres. Una frase de varias palabras es fácil de recordar y segura.");
        }

        if (length > MaxPasswordLength)
        {
            errors.Add($"La contraseña no puede superar los {MaxPasswordLength} caracteres.");
        }

        if (candidate.Length > 0 && string.IsNullOrWhiteSpace(candidate))
        {
            errors.Add("La contraseña no puede estar formada solo por espacios.");
        }

        if (CommonPasswords.Value.Contains(candidate.Trim()))
        {
            errors.Add("Esa contraseña es demasiado común y fácil de adivinar. Elige otra.");
        }

        if (ContainsIdentity(candidate, userName, email))
        {
            errors.Add("La contraseña no puede contener tu nombre de usuario ni tu correo.");
        }

        return errors.Count == 0 ? PasswordPolicyResult.Valid : new PasswordPolicyResult(false, errors);
    }

    /// <summary>Indica si la contraseña aparece en la lista de contraseñas comunes.</summary>
    /// <param name="password">Contraseña.</param>
    /// <returns><c>true</c> si es común.</returns>
    public static bool IsCommonPassword(string password) => CommonPasswords.Value.Contains((password ?? string.Empty).Trim());

    private static bool ContainsIdentity(string password, string? userName, string? email)
    {
        if (password.Length == 0)
        {
            return false;
        }

        var fragments = new List<string>();
        if (!string.IsNullOrWhiteSpace(userName))
        {
            fragments.Add(userName.Trim());
        }

        if (!string.IsNullOrWhiteSpace(email))
        {
            string trimmedEmail = email.Trim();
            fragments.Add(trimmedEmail);
            int at = trimmedEmail.IndexOf('@', StringComparison.Ordinal);
            if (at > 0)
            {
                fragments.Add(trimmedEmail[..at]);
            }
        }

        return fragments.Any(fragment => fragment.Length >= MinIdentityFragmentLength
            && password.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> LoadCommonPasswords()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(CommonPasswordsResource);
        if (stream is null)
        {
            throw new InvalidOperationException($"No se encontró el recurso embebido {CommonPasswordsResource}.");
        }

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            string entry = line.Trim();
            if (entry.Length > 0 && !entry.StartsWith('#'))
            {
                set.Add(entry);
            }
        }

        return set;
    }
}
