using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace ElectronicaLab.Desktop.Converters;

/// <summary><c>true</c> → Collapsed; <c>false</c> → Visible.</summary>
public sealed class InverseBooleanToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Visibility visibility && visibility != Visibility.Visible;
}

/// <summary>Invierte un booleano (p. ej. <c>IsEnabled="{Binding IsBusy, Converter=...}"</c>).</summary>
public sealed class InverseBooleanConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}

/// <summary>
/// Visible si <c>value.ToString()</c> coincide con el parámetro (útil para pasos y enums).
/// Admite varios valores separados por coma: <c>ConverterParameter=EnterCode,RecoveryCode</c>.
/// </summary>
public sealed class EqualsToVisibilityConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string? current = value?.ToString();
        string[] accepted = (parameter?.ToString() ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return current is not null && accepted.Contains(current, StringComparer.Ordinal) ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Enlaza un enum con <c>RadioButton.IsChecked</c> (parámetro = nombre del valor).</summary>
public sealed class EnumToBooleanConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not null && string.Equals(value.ToString(), parameter?.ToString(), StringComparison.Ordinal);

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is true && parameter is not null)
        {
            Type enumType = Nullable.GetUnderlyingType(targetType) ?? targetType;
            return Enum.Parse(enumType, parameter.ToString()!);
        }

        return Binding.DoNothing;
    }
}

/// <summary>Collapsed si el valor es <c>null</c> o texto vacío; Visible en otro caso.</summary>
public sealed class NullToCollapsedConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is null || (value is string text && text.Length == 0) ? Visibility.Collapsed : Visibility.Visible;

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Muestra un número opcional con formato o un guion si es <c>null</c> (parámetro = formato, p. ej. <c>N2</c>).</summary>
public sealed class NullableNumberConverter : IValueConverter
{
    /// <summary>Texto cuando no hay valor.</summary>
    public const string MissingValueText = "—";

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        string format = parameter?.ToString() ?? "N2";
        return value switch
        {
            double number when double.IsFinite(number) => number.ToString(format, culture),
            float number when float.IsFinite(number) => number.ToString(format, culture),
            _ => MissingValueText,
        };
    }

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
