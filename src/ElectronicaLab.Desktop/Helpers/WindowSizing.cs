using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace ElectronicaLab.Desktop.Helpers;

/// <summary>
/// Solo presentación (QA2-018): calcula el área de trabajo (sin la barra de tareas) del monitor en el que se abre una
/// ventana, para acotar su tamaño a ese monitor y no al principal (<see cref="SystemParameters.WorkArea"/>). Con dos
/// pantallas, un diálogo abierto desde la ventana principal en un monitor pequeño cabe entero en ese monitor.
/// </summary>
internal static class WindowSizing
{
    private const uint MonitorDefaultToNearest = 2;

    /// <summary>
    /// Llama a <paramref name="fit"/> con el área de trabajo del monitor de la ventana dueña (o de la propia ventana) en
    /// cuanto la ventana tiene identificador de Windows y antes de mostrarse; al cargarse, la mantiene dentro de esa área.
    /// </summary>
    /// <param name="window">Ventana o diálogo que se va a mostrar.</param>
    /// <param name="fit">Ajuste de tamaño de la ventana (recibe el área de trabajo en unidades independientes del dispositivo).</param>
    public static void FitToOwnerMonitorWhenShown(Window window, Action<Rect> fit)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(fit);

        void OnSourceInitialized(object? sender, EventArgs e)
        {
            window.SourceInitialized -= OnSourceInitialized;
            fit(GetWorkArea(window));
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            window.Loaded -= OnLoaded;
            KeepInside(window, GetWorkArea(window));
        }

        window.SourceInitialized += OnSourceInitialized;
        window.Loaded += OnLoaded;
    }

    /// <summary>
    /// Área de trabajo, en unidades independientes del dispositivo, del monitor de la ventana dueña (si la hay y ya se
    /// muestra), de la ventana principal o de la propia ventana. Si nada de eso tiene identificador todavía, la del
    /// monitor principal.
    /// </summary>
    /// <param name="window">Ventana de referencia.</param>
    /// <returns>Área de trabajo del monitor.</returns>
    public static Rect GetWorkArea(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        foreach (Window? candidate in new[] { window.Owner, System.Windows.Application.Current?.MainWindow, window })
        {
            if (candidate is null)
            {
                continue;
            }

            IntPtr handle = new WindowInteropHelper(candidate).Handle;
            if (handle == IntPtr.Zero || PresentationSource.FromVisual(candidate) is not { CompositionTarget: { } target })
            {
                continue;
            }

            IntPtr monitor = NativeMethods.MonitorFromWindow(handle, MonitorDefaultToNearest);
            var info = new NativeMethods.MonitorInfo { Size = Marshal.SizeOf<NativeMethods.MonitorInfo>() };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
            {
                continue;
            }

            // Píxeles físicos → unidades WPF con la escala de la ventana de referencia (la que decide el monitor).
            Matrix fromDevice = target.TransformFromDevice;
            Point topLeft = fromDevice.Transform(new Point(info.Work.Left, info.Work.Top));
            Point bottomRight = fromDevice.Transform(new Point(info.Work.Right, info.Work.Bottom));
            return new Rect(topLeft, bottomRight);
        }

        return SystemParameters.WorkArea;
    }

    /// <summary>Desplaza la ventana lo justo para que quede entera dentro del área (si cabe).</summary>
    /// <param name="window">Ventana ya colocada.</param>
    /// <param name="workArea">Área de trabajo del monitor.</param>
    private static void KeepInside(Window window, Rect workArea)
    {
        if (window.WindowState != WindowState.Normal || double.IsNaN(window.Left) || double.IsNaN(window.Top))
        {
            return;
        }

        double width = window.ActualWidth;
        double height = window.ActualHeight;
        window.Left = Math.Max(workArea.Left, Math.Min(window.Left, workArea.Right - width));
        window.Top = Math.Max(workArea.Top, Math.Min(window.Top, workArea.Bottom - height));
    }

    private static class NativeMethods
    {
        [DllImport("user32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "GetMonitorInfoW")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public uint Flags;
        }
    }
}
