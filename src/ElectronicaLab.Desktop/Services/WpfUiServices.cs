using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ElectronicaLab.Desktop.Services;

/// <summary>Despachador sobre el <see cref="Dispatcher"/> de la aplicación WPF.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    /// <inheritdoc />
    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);
    }
}

/// <summary>Fábrica de temporizadores basados en <see cref="DispatcherTimer"/>.</summary>
public sealed class DispatcherUiTimerFactory : IUiTimerFactory
{
    /// <inheritdoc />
    public IUiTimer Create(TimeSpan interval, Action tick) => new DispatcherUiTimer(interval, tick);

    private sealed class DispatcherUiTimer : IUiTimer
    {
        private readonly DispatcherTimer _timer;
        private readonly Action _tick;

        public DispatcherUiTimer(TimeSpan interval, Action tick)
        {
            _tick = tick;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            _timer.Tick += OnTick;
        }

        public void Start() => _timer.Start();

        public void Pause() => _timer.Stop();

        public void Dispose()
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
        }

        private void OnTick(object? sender, EventArgs e) => _tick();
    }
}

/// <summary>
/// Portapapeles de Windows con reintentos (otro proceso puede tenerlo abierto: COMException 0x800401D0) y marcando los
/// datos para que no entren en el historial (Win+V) ni se sincronicen en la nube (QA-008).
/// </summary>
public sealed class WpfClipboardService : IClipboardService
{
    /// <summary>Intentos al acceder al portapapeles.</summary>
    public const int MaxAttempts = 5;

    /// <summary>Espera entre intentos [ms].</summary>
    public const int RetryDelayMilliseconds = 60;

    // Formatos documentados por Windows para excluir contenido del historial y del portapapeles en la nube.
    private const string ExcludeFromMonitoringFormat = "ExcludeClipboardContentFromMonitorProcessing";
    private const string CanIncludeInHistoryFormat = "CanIncludeInClipboardHistory";
    private const string CanUploadToCloudFormat = "CanUploadToCloudClipboard";

    /// <inheritdoc />
    public bool SetText(string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        data.SetData(ExcludeFromMonitoringFormat, new System.IO.MemoryStream(new byte[1]));
        data.SetData(CanIncludeInHistoryFormat, new System.IO.MemoryStream(BitConverter.GetBytes(0)));
        data.SetData(CanUploadToCloudFormat, new System.IO.MemoryStream(BitConverter.GetBytes(0)));
        return TryClipboard(() => Clipboard.SetDataObject(data, copy: true));
    }

    /// <inheritdoc />
    public void ClearIfContains(string text) => TryClipboard(() =>
    {
        if (Clipboard.ContainsText() && string.Equals(Clipboard.GetText(), text, StringComparison.Ordinal))
        {
            Clipboard.Clear();
        }
    });

    private static bool TryClipboard(Action action)
    {
        for (int attempt = 1; attempt <= MaxAttempts; attempt++)
        {
            try
            {
                action();
                return true;
            }
            catch (System.Runtime.InteropServices.ExternalException) when (attempt < MaxAttempts)
            {
                Thread.Sleep(RetryDelayMilliseconds);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return false;
            }
        }

        return false;
    }
}

/// <summary>Guardado de archivos de texto con el diálogo estándar de Windows.</summary>
public sealed class WpfFileDialogService : IFileDialogService
{
    /// <inheritdoc />
    public bool SaveTextFile(string suggestedFileName, string content)
    {
        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = ".txt",
            Filter = "Texto (*.txt)|*.txt",
            AddExtension = true,
            OverwritePrompt = true,
        };
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        System.IO.File.WriteAllText(dialog.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return true;
    }

    /// <inheritdoc />
    public string? PickSavePath(string suggestedFileName, IReadOnlyList<FileTypeOption> fileTypes)
    {
        ArgumentNullException.ThrowIfNull(fileTypes);
        if (fileTypes.Count == 0)
        {
            throw new ArgumentException("Indica al menos un tipo de archivo.", nameof(fileTypes));
        }

        var dialog = new SaveFileDialog
        {
            FileName = suggestedFileName,
            DefaultExt = fileTypes[0].Extension,
            Filter = string.Join("|", fileTypes.Select(type => $"{type.Description} (*{type.Extension})|*{type.Extension}")),
            FilterIndex = 1,
            AddExtension = true,
            OverwritePrompt = true,
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }
}

/// <summary>Impresión de texto plano con <see cref="PrintDialog"/>.</summary>
public sealed class WpfPrintService : IPrintService
{
    private const double PagePadding = 48;
    private const double BodyFontSize = 14;

    /// <inheritdoc />
    public bool PrintText(string title, string content)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
        {
            return false;
        }

        var document = new FlowDocument(new Paragraph(new Run(content)))
        {
            PagePadding = new Thickness(PagePadding),
            FontFamily = new FontFamily("Consolas"),
            FontSize = BodyFontSize,
            ColumnWidth = double.PositiveInfinity,
        };
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, title);
        return true;
    }
}

/// <summary>Versión y copyright leídos de los metadatos del ejecutable (Directory.Build.props).</summary>
public sealed class AssemblyAppInfo : IAppInfo
{
    /// <summary>Crea la información a partir del ensamblado de entrada.</summary>
    public AssemblyAppInfo()
    {
        Assembly assembly = Assembly.GetEntryAssembly() ?? typeof(AssemblyAppInfo).Assembly;
        CopyrightText = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "© 2026 Electrónica Lab";
        string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString() ?? "0.0.0";

        // Quita el sufijo "+<commit>" que añade el SDK.
        int plus = version.IndexOf('+', StringComparison.Ordinal);
        VersionText = "Versión " + (plus > 0 ? version[..plus] : version);
    }

    /// <inheritdoc />
    public string CopyrightText { get; }

    /// <inheritdoc />
    public string VersionText { get; }
}
