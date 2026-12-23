using System.Windows;
using System.Windows.Input;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>
/// Propiedad adjunta que ejecuta un comando del ViewModel cuando el elemento se carga, sin código en el code-behind.
/// Uso: <c>behaviors:ViewEvents.LoadedCommand="{Binding StartCommand}"</c>.
/// </summary>
public static class ViewEvents
{
    /// <summary>Comando a ejecutar en <see cref="FrameworkElement.Loaded"/>.</summary>
    public static readonly DependencyProperty LoadedCommandProperty = DependencyProperty.RegisterAttached(
        "LoadedCommand",
        typeof(ICommand),
        typeof(ViewEvents),
        new PropertyMetadata(null, OnLoadedCommandChanged));

    /// <summary>Obtiene el comando.</summary>
    /// <param name="element">Elemento.</param>
    /// <returns>Comando.</returns>
    public static ICommand? GetLoadedCommand(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (ICommand?)element.GetValue(LoadedCommandProperty);
    }

    /// <summary>Asigna el comando.</summary>
    /// <param name="element">Elemento.</param>
    /// <param name="value">Comando.</param>
    public static void SetLoadedCommand(DependencyObject element, ICommand? value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(LoadedCommandProperty, value);
    }

    private static void OnLoadedCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element)
        {
            return;
        }

        element.Loaded -= OnLoaded;
        if (e.NewValue is ICommand)
        {
            element.Loaded += OnLoaded;
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;

        // Solo la primera carga: una ventana puede volver a dispararlo al cambiar de tema o de DPI.
        element.Loaded -= OnLoaded;
        ICommand? command = GetLoadedCommand(element);
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }
}
