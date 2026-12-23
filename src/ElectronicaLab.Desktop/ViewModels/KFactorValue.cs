using System.ComponentModel;
using System.Globalization;

namespace ElectronicaLab.Desktop.ViewModels;

/// <summary>
/// Factor K tal como lo edita el usuario (QA-002). Acepta coma o punto como separador decimal y rechaza separadores de
/// miles, exponentes y signos: en es-BO el punto es separador de miles y el conversor estándar de WPF leía "100.5" como 1005.
/// Si el texto no es válido conserva lo escrito y un mensaje de error en lugar de lanzar, para mostrarlo junto al campo.
/// </summary>
[TypeConverter(typeof(KFactorValueConverter))]
public readonly record struct KFactorValue
{
    /// <summary>Formato de presentación: hasta 6 decimales, sin separador de miles.</summary>
    public const string DisplayFormat = "0.######";

    /// <summary>Mensaje si el campo queda vacío.</summary>
    public const string EmptyMessage = "Escribe el factor K (pulsos por litro).";

    /// <summary>Mensaje si se usan separadores de miles o varios separadores.</summary>
    public const string GroupingMessage = "Usa una sola coma o un solo punto como decimal, sin separador de miles (por ejemplo 100,5).";

    /// <summary>Mensaje si hay caracteres no numéricos.</summary>
    public const string InvalidCharactersMessage = "Escribe solo números, con coma o punto decimal (por ejemplo 100,5).";

    /// <summary>Mensaje si el valor no es mayor que cero.</summary>
    public const string NonPositiveMessage = "El factor K debe ser un número mayor que cero.";

    /// <summary>Crea un valor a partir de un número (se valida).</summary>
    /// <param name="value">Número.</param>
    public KFactorValue(double value)
    {
        Value = value;
        Text = null;
        Error = double.IsFinite(value) && value > 0 ? null : NonPositiveMessage;
    }

    private KFactorValue(string text, string error)
    {
        Value = double.NaN;
        Text = text;
        Error = error;
    }

    /// <summary>Número (NaN si el texto no se pudo interpretar).</summary>
    public double Value { get; }

    /// <summary>Texto escrito, solo cuando no se pudo interpretar (para no borrar lo que escribió el usuario).</summary>
    public string? Text { get; }

    /// <summary>Error para el usuario, o <c>null</c> si el valor es válido.</summary>
    public string? Error { get; }

    /// <summary><c>true</c> si es un número finito mayor que cero.</summary>
    public bool IsValid => Error is null;

    /// <summary>Convierte a <see cref="double"/>.</summary>
    /// <param name="value">Factor.</param>
    public static implicit operator double(KFactorValue value) => value.Value;

    /// <summary>Convierte desde <see cref="double"/>.</summary>
    /// <param name="value">Número.</param>
    public static implicit operator KFactorValue(double value) => new(value);

    /// <summary>Alternativa con nombre al operador implícito.</summary>
    /// <returns>Número.</returns>
    public double ToDouble() => Value;

    /// <summary>Alternativa con nombre al operador implícito.</summary>
    /// <param name="value">Número.</param>
    /// <returns>Factor.</returns>
    public static KFactorValue FromDouble(double value) => new(value);

    /// <summary>Interpreta lo que escribió el usuario. Nunca lanza.</summary>
    /// <param name="text">Texto.</param>
    /// <returns>Factor válido, o con <see cref="Error"/> si no lo es.</returns>
    public static KFactorValue Parse(string? text)
    {
        string trimmed = (text ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            return new KFactorValue(trimmed, EmptyMessage);
        }

        int separators = 0;
        foreach (char character in trimmed)
        {
            if (character is ',' or '.')
            {
                separators++;
            }
            else if (!char.IsAsciiDigit(character))
            {
                return new KFactorValue(trimmed, InvalidCharactersMessage);
            }
        }

        if (separators > 1)
        {
            return new KFactorValue(trimmed, GroupingMessage);
        }

        string normalized = trimmed.Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value)
            ? new KFactorValue(value)
            : new KFactorValue(trimmed, InvalidCharactersMessage);
    }

    /// <summary>Texto para el campo: lo escrito si no es válido; si no, el número con la cultura indicada.</summary>
    /// <param name="provider">Cultura (es-BO en la app).</param>
    /// <returns>Texto.</returns>
    public string ToString(IFormatProvider? provider) => Text ?? Value.ToString(DisplayFormat, provider);

    /// <inheritdoc />
    public override string ToString() => ToString(CultureInfo.CurrentCulture);
}

/// <summary>Conversor de WPF para <see cref="KFactorValue"/>: usa <see cref="KFactorValue.Parse"/> (nunca lanza).</summary>
public sealed class KFactorValueConverter : TypeConverter
{
    /// <inheritdoc />
    public override bool CanConvertFrom(ITypeDescriptorContext? context, Type sourceType) =>
        sourceType == typeof(string) || sourceType == typeof(double) || base.CanConvertFrom(context, sourceType);

    /// <inheritdoc />
    public override bool CanConvertTo(ITypeDescriptorContext? context, Type? destinationType) =>
        destinationType == typeof(string) || destinationType == typeof(double) || base.CanConvertTo(context, destinationType);

    /// <inheritdoc />
    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) => value switch
    {
        string text => KFactorValue.Parse(text),
        double number => new KFactorValue(number),
        _ => base.ConvertFrom(context, culture, value),
    };

    /// <inheritdoc />
    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType)
    {
        if (value is KFactorValue factor)
        {
            if (destinationType == typeof(string))
            {
                return factor.ToString(culture ?? CultureInfo.CurrentCulture);
            }

            if (destinationType == typeof(double))
            {
                return factor.Value;
            }
        }

        return base.ConvertTo(context, culture, value, destinationType);
    }
}
