using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ElectronicaLab.Desktop.Behaviors;

/// <summary>
/// Comportamiento puramente visual de las ventanas sin borde nativo (barra de título propia con <c>WindowChrome</c>):
/// conecta los botones minimizar/maximizar/restaurar/cerrar con <see cref="SystemCommands"/> y pide a Windows 11
/// esquinas redondeadas. No contiene lógica de negocio. Lo aplican los estilos <c>Style.Window.*</c>.
/// </summary>
public static class WindowChromeAssist
{
    /// <summary>Activa el comportamiento en una <see cref="Window"/>.</summary>
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(WindowChromeAssist),
        new PropertyMetadata(false, OnIsEnabledChanged));

    /// <summary>Muestra u oculta el botón cerrar de la barra de título (la ventana de carga no lo muestra).</summary>
    public static readonly DependencyProperty ShowCloseButtonProperty = DependencyProperty.RegisterAttached(
        "ShowCloseButton",
        typeof(bool),
        typeof(WindowChromeAssist),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.Inherits));

    // DWMWA_WINDOW_CORNER_PREFERENCE (Windows 11 22000+). En Windows 10 la llamada falla sin efecto.
    private const int DwmWindowCornerPreference = 33;
    private const int DwmCornerRound = 2;

    /// <summary>Lee <see cref="IsEnabledProperty"/>.</summary>
    /// <param name="element">Ventana.</param>
    /// <returns>Valor.</returns>
    public static bool GetIsEnabled(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(IsEnabledProperty);
    }

    /// <summary>Escribe <see cref="IsEnabledProperty"/>.</summary>
    /// <param name="element">Ventana.</param>
    /// <param name="value">Valor.</param>
    public static void SetIsEnabled(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(IsEnabledProperty, value);
    }

    /// <summary>Lee <see cref="ShowCloseButtonProperty"/>.</summary>
    /// <param name="element">Ventana.</param>
    /// <returns>Valor.</returns>
    public static bool GetShowCloseButton(DependencyObject element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return (bool)element.GetValue(ShowCloseButtonProperty);
    }

    /// <summary>Escribe <see cref="ShowCloseButtonProperty"/>.</summary>
    /// <param name="element">Ventana.</param>
    /// <param name="value">Valor.</param>
    public static void SetShowCloseButton(DependencyObject element, bool value)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.SetValue(ShowCloseButtonProperty, value);
    }

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not Window window || e.NewValue is not true)
        {
            return;
        }

        window.CommandBindings.Add(new CommandBinding(SystemCommands.CloseWindowCommand, (_, _) => SystemCommands.CloseWindow(window)));
        window.CommandBindings.Add(new CommandBinding(
            SystemCommands.MinimizeWindowCommand,
            (_, _) => SystemCommands.MinimizeWindow(window),
            (_, args) => args.CanExecute = window.ResizeMode != ResizeMode.NoResize));
        window.CommandBindings.Add(new CommandBinding(
            SystemCommands.MaximizeWindowCommand,
            (_, _) => SystemCommands.MaximizeWindow(window),
            (_, args) => args.CanExecute = CanResize(window)));
        window.CommandBindings.Add(new CommandBinding(
            SystemCommands.RestoreWindowCommand,
            (_, _) => SystemCommands.RestoreWindow(window),
            (_, args) => args.CanExecute = CanResize(window)));
        window.SourceInitialized += OnSourceInitialized;
    }

    private static bool CanResize(Window window) =>
        window.ResizeMode is ResizeMode.CanResize or ResizeMode.CanResizeWithGrip;

    private static void OnSourceInitialized(object? sender, EventArgs e)
    {
        if (sender is not Window window)
        {
            return;
        }

        window.SourceInitialized -= OnSourceInitialized;
        IntPtr handle = new WindowInteropHelper(window).Handle;
        int preference = DwmCornerRound;

        // Solo estética: si el sistema no lo admite (Windows 10) se ignora el resultado.
        _ = NativeMethods.DwmSetWindowAttribute(handle, DwmWindowCornerPreference, ref preference, sizeof(int));
    }

    private static class NativeMethods
    {
        [DllImport("dwmapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
