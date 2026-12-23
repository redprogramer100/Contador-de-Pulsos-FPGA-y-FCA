using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>
/// Propiedad adjunta para <see cref="PasswordBox"/>: ejecuta un comando en cada cambio pasando un
/// <see cref="PasswordBoxSecretInput"/> (p. ej. para el indicador de fortaleza), sin enlazar la contraseña como texto.
/// Uso: <c>behaviors:PasswordBoxAssist.PasswordChangedCommand="{Binding EvaluatePasswordStrengthCommand}"</c>.
/// </summary>
public static class PasswordBoxAssist
{
    /// <summary>Comando a ejecutar cuando cambia la contraseña.</summary>
    public static readonly DependencyProperty PasswordChangedCommandProperty = DependencyProperty.RegisterAttached(
        "PasswordChangedCommand",
        typeof(ICommand),
        typeof(PasswordBoxAssist),
        new PropertyMetadata(null, OnPasswordChangedCommandChanged));

    /// <summary>Obtiene el comando.</summary>
    /// <param name="element">Elemento.</param>
    /// <returns>Comando.</returns>
    public static ICommand? GetPasswordChangedCommand(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (ICommand?)element.GetValue(PasswordChangedCommandProperty);
    }

    /// <summary>Asigna el comando.</summary>
    /// <param name="element">Elemento.</param>
    /// <param name="value">Comando.</param>
    public static void SetPasswordChangedCommand(DependencyObject element, ICommand? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(PasswordChangedCommandProperty, value);
    }

    private static void OnPasswordChangedCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox passwordBox)
        {
            return;
        }

        passwordBox.PasswordChanged -= OnPasswordChanged;
        if (e.NewValue is ICommand)
        {
            passwordBox.PasswordChanged += OnPasswordChanged;
        }
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var passwordBox = (PasswordBox)sender;
        ICommand? command = GetPasswordChangedCommand(passwordBox);
        var input = new PasswordBoxSecretInput(passwordBox);
        if (command?.CanExecute(input) == true)
        {
            command.Execute(input);
        }
    }
}
