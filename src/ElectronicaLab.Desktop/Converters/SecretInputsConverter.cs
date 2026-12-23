using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;
using ElectronicaLab.Desktop.Behaviors;
using ElectronicaLab.Desktop.Services;

namespace ElectronicaLab.Desktop.Converters;

/// <summary>
/// Convierte uno o varios <see cref="PasswordBox"/> (enlazados por <c>ElementName</c>) en <see cref="SecretInputs"/>
/// para el <c>CommandParameter</c>. La contraseña no se lee aquí: solo cuando el comando se ejecuta.
/// <example>
/// <code>
/// &lt;Button.CommandParameter&gt;
///   &lt;MultiBinding Converter="{StaticResource SecretInputsConverter}"&gt;
///     &lt;Binding ElementName="NewPasswordBox"/&gt;
///     &lt;Binding ElementName="ConfirmPasswordBox"/&gt;
///   &lt;/MultiBinding&gt;
/// &lt;/Button.CommandParameter&gt;
/// </code>
/// </example>
/// </summary>
public sealed class SecretInputsConverter : IMultiValueConverter, IValueConverter
{
    /// <inheritdoc />
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new SecretInputs(values.OfType<PasswordBox>().Select(box => new PasswordBoxSecretInput(box)));
    }

    /// <inheritdoc />
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        new SecretInputs(value is PasswordBox box ? [new PasswordBoxSecretInput(box)] : []);

    /// <inheritdoc />
    public object[] ConvertBack(object value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <inheritdoc />
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
