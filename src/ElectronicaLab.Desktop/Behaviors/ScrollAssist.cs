using System.Windows;
using System.Windows.Threading;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>
/// Propiedad adjunta solo visual: cuando el elemento pasa a ser visible, se desplaza el <c>ScrollViewer</c> que lo contiene
/// para mostrarlo entero (p. ej. el resultado de «Probar filtro», que aparece al final de una columna con desplazamiento).
/// Uso: <c>behaviors:ScrollAssist.BringIntoViewWhenShown="True"</c>.
/// </summary>
public static class ScrollAssist
{
    /// <summary><c>true</c> para desplazar el contenedor hasta el elemento cada vez que se hace visible.</summary>
    public static readonly DependencyProperty BringIntoViewWhenShownProperty = DependencyProperty.RegisterAttached(
        "BringIntoViewWhenShown",
        typeof(bool),
        typeof(ScrollAssist),
        new PropertyMetadata(false, OnBringIntoViewWhenShownChanged));

    /// <summary>Obtiene el valor.</summary>
    /// <param name="element">Elemento.</param>
    /// <returns>Valor.</returns>
    public static bool GetBringIntoViewWhenShown(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(BringIntoViewWhenShownProperty);
    }

    /// <summary>Asigna el valor.</summary>
    /// <param name="element">Elemento.</param>
    /// <param name="value">Valor.</param>
    public static void SetBringIntoViewWhenShown(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(BringIntoViewWhenShownProperty, value);
    }

    private static void OnBringIntoViewWhenShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.IsVisibleChanged -= OnIsVisibleChanged;
        if (e.NewValue is true)
        {
            element.IsVisibleChanged += OnIsVisibleChanged;
        }
    }

    private static void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
        {
            return;
        }

        // Tras el layout, para que el elemento ya tenga su tamaño definitivo.
        var element = (FrameworkElement)sender;
        element.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => element.BringIntoView()));
    }
}
