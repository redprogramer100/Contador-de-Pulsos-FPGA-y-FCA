using System.Globalization;

namespace ElectronicaLab.Desktop.ViewModels.Instruments;

/// <summary>
/// Números de la «Configuración de patrones». A diferencia de <c>DecimalText</c> (tabla de mediciones), aquí hacen falta
/// signo y notación científica (b3 ≈ −9·10⁻¹⁴) y no se puede perder ninguna cifra: se muestran con el formato de ida y
/// vuelta («R») en la cultura actual y se aceptan con coma o punto decimal, signo y exponente, sin separador de miles.
/// </summary>
internal static class EditorNumber
{
    /// <summary>Interpreta el texto. Nunca lanza.</summary>
    /// <param name="text">Texto escrito (p. ej. «0,9991», «-4,85E-07», «1.5e3»).</param>
    /// <param name="value">Número, si es válido.</param>
    /// <returns><c>true</c> si es un número finito.</returns>
    public static bool TryParse(string? text, out double value)
    {
        value = double.NaN;
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0 || trimmed.Count(character => character is ',' or '.') > 1)
        {
            return false;
        }

        if (trimmed.Any(character => !char.IsAsciiDigit(character) && character is not (',' or '.' or '-' or '+' or 'e' or 'E')))
        {
            return false;
        }

        return double.TryParse(trimmed.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    /// <summary>Texto de ida y vuelta (sin perder cifras) con el separador decimal de la cultura actual.</summary>
    /// <param name="value">Número.</param>
    /// <returns>Texto, o vacío si no es finito.</returns>
    public static string Format(double value) => double.IsFinite(value) ? value.ToString("R", CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>Como <see cref="Format(double)"/>, vacío si es <c>null</c>.</summary>
    /// <param name="value">Número opcional.</param>
    /// <returns>Texto.</returns>
    public static string Format(double? value) => value is { } number ? Format(number) : string.Empty;

    /// <summary><c>true</c> si el texto está escrito y no es un número válido (para marcar el campo en rojo).</summary>
    /// <param name="text">Texto.</param>
    /// <returns>Resultado.</returns>
    public static bool IsWrittenAndInvalid(string? text) => !string.IsNullOrWhiteSpace(text) && !TryParse(text, out _);
}
