using System.Net.Mail;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.Security;

namespace ElectronicaLab.Application.Accounts;

/// <summary>
/// Valida los datos de alta de una cuenta (usuario, correo y contraseña) y devuelve mensajes claros en español.
/// Se usa en el asistente de primer arranque y en el alta por el administrador.
/// </summary>
public sealed partial class AccountRequestValidator
{
    /// <summary>Longitud máxima de un correo según RFC 5321.</summary>
    public const int MaxEmailLength = 254;

    private readonly IPasswordPolicy _passwordPolicy;

    /// <summary>Crea el validador.</summary>
    /// <param name="passwordPolicy">Política de contraseñas.</param>
    public AccountRequestValidator(IPasswordPolicy passwordPolicy)
    {
        _passwordPolicy = passwordPolicy;
    }

    /// <summary>Valida la solicitud completa.</summary>
    /// <param name="request">Datos del formulario.</param>
    /// <returns>Lista de errores (vacía si todo es correcto).</returns>
    public IReadOnlyList<string> Validate(CreateAccountRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new List<string>();

        string userName = request.UserName?.Trim() ?? string.Empty;
        if (!UserNamePattern().IsMatch(userName))
        {
            errors.Add("El usuario debe tener entre 3 y 32 caracteres: letras sin tilde, números, punto, guion o guion bajo.");
        }

        if (!IsValidEmail(request.Email))
        {
            errors.Add("Escribe un correo válido, por ejemplo nombre@empresa.com.");
        }

        errors.AddRange(ValidateNewPassword(request.Password, request.ConfirmPassword, userName, request.Email));
        return errors;
    }

    /// <summary>Valida una contraseña nueva y su confirmación.</summary>
    /// <param name="password">Contraseña nueva.</param>
    /// <param name="confirmPassword">Repetición.</param>
    /// <param name="userName">Usuario (para impedir que la contraseña lo contenga).</param>
    /// <param name="email">Correo (ídem).</param>
    /// <returns>Lista de errores (vacía si es válida).</returns>
    public IReadOnlyList<string> ValidateNewPassword(string? password, string? confirmPassword, string? userName, string? email)
    {
        var errors = new List<string>();
        string candidate = password ?? string.Empty;
        if (!string.Equals(candidate, confirmPassword ?? string.Empty, StringComparison.Ordinal))
        {
            errors.Add("Las contraseñas no coinciden.");
        }

        PasswordPolicyResult policy = _passwordPolicy.Validate(candidate, userName, email);
        errors.AddRange(policy.Errors);
        return errors;
    }

    /// <summary>Comprueba si un texto es un correo con formato válido.</summary>
    /// <param name="email">Texto.</param>
    /// <returns><c>true</c> si es válido.</returns>
    public static bool IsValidEmail(string? email)
    {
        string value = email?.Trim() ?? string.Empty;
        if (value.Length is 0 or > MaxEmailLength || value.Contains(' ', StringComparison.Ordinal))
        {
            return false;
        }

        // MailAddress acepta "Nombre <correo>"; se exige que la dirección sea exactamente lo escrito.
        return MailAddress.TryCreate(value, out MailAddress? parsed)
            && string.Equals(parsed.Address, value, StringComparison.OrdinalIgnoreCase)
            && parsed.Host.Contains('.', StringComparison.Ordinal);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{3,32}$", RegexOptions.CultureInvariant)]
    private static partial Regex UserNamePattern();
}
