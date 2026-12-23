using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>
/// Propiedades adjuntas puramente visuales para campos y botones del tema:
/// <list type="bullet">
/// <item><see cref="IconProperty"/>: icono vectorial que muestran las plantillas de botones, campos y avisos.</item>
/// <item><see cref="IsRevealEnabledProperty"/>: botón "mostrar contraseña" en un <see cref="PasswordBox"/> (también con Alt+F8).</item>
/// </list>
/// Mostrar la contraseña no usa ningún <c>Binding</c>: el texto se copia al <c>TextBlock</c> de la plantilla
/// (<c>PART_RevealText</c>) solo mientras el botón está pulsado y se borra al soltarlo, al perder el foco o al ocultarse.
/// </summary>
public static class FieldAssist
{
    /// <summary>Icono (geometría 24×24) que dibuja la plantilla.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon",
        typeof(Geometry),
        typeof(FieldAssist),
        new PropertyMetadata(null));

    /// <summary>Activa el botón mostrar/ocultar de un <see cref="PasswordBox"/>.</summary>
    public static readonly DependencyProperty IsRevealEnabledProperty = DependencyProperty.RegisterAttached(
        "IsRevealEnabled",
        typeof(bool),
        typeof(FieldAssist),
        new PropertyMetadata(false, OnIsRevealEnabledChanged));

    private const string RevealToggleName = "PART_RevealToggle";
    private const string RevealTextName = "PART_RevealText";
    private const string ContentHostName = "PART_ContentHost";

    /// <summary>Lee <see cref="IconProperty"/>.</summary>
    /// <param name="element">Elemento.</param>
    /// <returns>Geometría o <c>null</c>.</returns>
    public static Geometry? GetIcon(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (Geometry?)element.GetValue(IconProperty);
    }

    /// <summary>Escribe <see cref="IconProperty"/>.</summary>
    /// <param name="element">Elemento.</param>
    /// <param name="value">Geometría.</param>
    public static void SetIcon(DependencyObject element, Geometry? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IconProperty, value);
    }

    /// <summary>Lee <see cref="IsRevealEnabledProperty"/>.</summary>
    /// <param name="element">Elemento.</param>
    /// <returns>Valor.</returns>
    public static bool GetIsRevealEnabled(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsRevealEnabledProperty);
    }

    /// <summary>Escribe <see cref="IsRevealEnabledProperty"/>.</summary>
    /// <param name="element">Elemento.</param>
    /// <param name="value">Valor.</param>
    public static void SetIsRevealEnabled(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsRevealEnabledProperty, value);
    }

    private static void OnIsRevealEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox passwordBox)
        {
            return;
        }

        passwordBox.Loaded -= OnPasswordBoxLoaded;
        if (e.NewValue is true)
        {
            passwordBox.Loaded += OnPasswordBoxLoaded;
        }
    }

    private static void OnPasswordBoxLoaded(object sender, RoutedEventArgs e)
    {
        var passwordBox = (PasswordBox)sender;
        passwordBox.Loaded -= OnPasswordBoxLoaded;
        passwordBox.ApplyTemplate();
        if (passwordBox.Template?.FindName(RevealToggleName, passwordBox) is not ToggleButton toggle)
        {
            return;
        }

        toggle.Checked += (_, _) => ShowRevealed(passwordBox, true);
        toggle.Unchecked += (_, _) => ShowRevealed(passwordBox, false);
        passwordBox.PasswordChanged += (_, _) =>
        {
            if (toggle.IsChecked == true)
            {
                SetRevealText(passwordBox, passwordBox.Password);
            }
        };
        passwordBox.PreviewKeyDown += (_, e) =>
        {
            // Alt+F8 muestra u oculta la contraseña sin ratón (como en el inicio de sesión de Windows; QA-016).
            if (e.Key == Key.System && e.SystemKey == Key.F8 && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                toggle.IsChecked = toggle.IsChecked != true;
                e.Handled = true;
            }
        };
        passwordBox.LostKeyboardFocus += (_, _) => toggle.IsChecked = false;
        passwordBox.IsVisibleChanged += (_, _) => toggle.IsChecked = false;
        passwordBox.Unloaded += (_, _) => toggle.IsChecked = false;
    }

    private static void ShowRevealed(PasswordBox passwordBox, bool reveal)
    {
        SetRevealText(passwordBox, reveal ? passwordBox.Password : string.Empty);
        if (passwordBox.Template?.FindName(ContentHostName, passwordBox) is UIElement host)
        {
            host.Opacity = reveal ? 0 : 1;
        }

        if (reveal)
        {
            passwordBox.Focus();
        }
    }

    private static void SetRevealText(PasswordBox passwordBox, string text)
    {
        if (passwordBox.Template?.FindName(RevealTextName, passwordBox) is TextBlock reveal)
        {
            reveal.Text = text;
            reveal.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
