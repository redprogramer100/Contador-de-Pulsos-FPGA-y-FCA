#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ElectronicaLab.Desktop.Diagnostics;

/// <summary>
/// Herramienta de desarrollo (solo Debug): si la variable de entorno <see cref="DirectoryVariable"/> apunta a una carpeta,
/// cada archivo <c>nombre.request</c> que aparezca en ella se atiende guardando <c>nombre.png</c> con la ventana activa
/// (o la principal) renderizada con <see cref="RenderTargetBitmap"/>. Sirve para documentar el asistente con capturas
/// desde UI Automation aunque la sesión de Windows esté bloqueada. No se compila en Release.
/// </summary>
internal sealed class DebugWindowCapture
{
    /// <summary>Variable de entorno con la carpeta de capturas.</summary>
    public const string DirectoryVariable = "ELECTRONICALAB_CAPTURE_DIR";

    private const string RequestExtension = ".request";
    private const double StandardDpi = 96;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(300);

    private readonly string _directory;
    private readonly DispatcherTimer _timer;

    private DebugWindowCapture(string directory)
    {
        _directory = directory;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollInterval };
        _timer.Tick += (_, _) => ServeRequests();
    }

    /// <summary>Arranca la herramienta si la variable de entorno está definida.</summary>
    public static void StartIfRequested()
    {
        string? directory = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        new DebugWindowCapture(Path.GetFullPath(directory))._timer.Start();
    }

    private void ServeRequests()
    {
        foreach (string request in Directory.EnumerateFiles(_directory, "*" + RequestExtension).ToList())
        {
            string name = Path.GetFileNameWithoutExtension(request);
            File.Delete(request);
            Window? window = System.Windows.Application.Current?.Windows.OfType<Window>().LastOrDefault(candidate => candidate.IsActive && candidate.IsVisible)
                ?? System.Windows.Application.Current?.MainWindow;
            if (window is { IsVisible: true })
            {
                Save(window, Path.Combine(_directory, name + ".png"));
            }
        }
    }

    private static void Save(Window window, string path)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY),
            StandardDpi * dpi.DpiScaleX,
            StandardDpi * dpi.DpiScaleY,
            PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream stream = File.Create(path);
        encoder.Save(stream);
    }
}
#endif
