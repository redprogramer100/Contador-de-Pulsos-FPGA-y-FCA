using System.Globalization;
using System.Windows.Data;

namespace ElectronicaLab.Desktop.Converters;

/// <summary>
/// Convierte el texto de fortaleza del ViewModel (<c>PasswordStrengthText</c>) en un nivel visual 0–4
/// para la barra segmentada: 0 = vacío, 1 = no válida, 2 = aceptable, 3 = buena, 4 = muy buena.
/// Solo presentación: si el texto cambia, la barra cae a 0 y el texto sigue visible.
/// </summary>
public sealed class PasswordStrengthLevelConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string text = value as string ?? string.Empty;
        if (text.Length == 0)
        {
            return 0;
        }

        if (text.StartsWith("No válida", StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (text.Contains("muy buena", StringComparison.OrdinalIgnoreCase))
        {
            return 4;
        }

        if (text.Contains("buena", StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        return text.Contains("aceptable", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// Clasifica el error porcentual del IBP en una banda visual: <c>None</c> (sin dato), <c>Ok</c>, <c>Warning</c> o <c>Danger</c>
/// según su valor absoluto. Umbrales por defecto ±0,5 % y ±1 % (ajustables en XAML). Solo color de presentación:
/// la tolerancia oficial del ensayo la decide el metrólogo.
/// </summary>
public sealed class ErrorBandConverter : IValueConverter
{
    /// <summary>Hasta este valor absoluto (incluido) la banda es <c>Ok</c>.</summary>
    public double WarningThreshold { get; set; } = 0.5;

    /// <summary>Por encima de este valor absoluto la banda es <c>Danger</c>.</summary>
    public double DangerThreshold { get; set; } = 1.0;

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not double number || !double.IsFinite(number))
        {
            return "None";
        }

        double magnitude = Math.Abs(number);
        if (magnitude <= WarningThreshold)
        {
            return "Ok";
        }

        return magnitude <= DangerThreshold ? "Warning" : "Danger";
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary><c>true</c> si el texto contiene el parámetro (sin distinguir mayúsculas). Útil para variar un icono según un mensaje.</summary>
public sealed class TextContainsConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && parameter is string fragment && fragment.Length > 0 &&
        text.Contains(fragment, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Primera letra en mayúscula de un texto (avatar con la inicial del usuario).</summary>
public sealed class InitialConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && text.Trim().Length > 0 ? text.Trim()[..1].ToUpper(culture) : "?";

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Número de orden 1-based con dos cifras para listas (índice de <c>AlternationIndex</c> + 1).</summary>
public sealed class OrdinalConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int index ? (index + 1).ToString("00", culture) : string.Empty;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Elige un pincel según un booleano (p. ej. borde rojo de un campo manual no válido).</summary>
public sealed class BooleanToBrushConverter : IValueConverter
{
    /// <summary>Pincel cuando el valor es <c>true</c>.</summary>
    public System.Windows.Media.Brush? TrueBrush { get; set; }

    /// <summary>Pincel cuando el valor es <c>false</c> o no es booleano.</summary>
    public System.Windows.Media.Brush? FalseBrush { get; set; }

    /// <inheritdoc />
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? TrueBrush : FalseBrush;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>
/// <c>true</c> si el valor absoluto del primer número coincide con el segundo (p. ej. resaltar el residual máximo del
/// ajuste: <c>Residual</c> frente a <c>MaxAbsoluteResidual</c>). Solo presentación.
/// </summary>
public sealed class AbsoluteEqualsConverter : IMultiValueConverter
{
    /// <inheritdoc />
    public object Convert(object?[] values, Type targetType, object? parameter, CultureInfo culture) =>
        values is [double value, double reference] && double.IsFinite(value) && Math.Abs(value).Equals(reference);

    /// <inheritdoc />
    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
