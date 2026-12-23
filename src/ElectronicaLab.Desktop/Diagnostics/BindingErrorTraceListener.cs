#if DEBUG
using System.Diagnostics;
using System.Text;

namespace ElectronicaLab.Desktop.Diagnostics;

/// <summary>
/// SOLO DEBUG: envía los errores de enlace de datos de WPF (p. ej. una propiedad mal escrita en un <c>{Binding}</c>) al log
/// de Serilog, para que el diseñador y el programador los vean sin el depurador de Visual Studio.
/// </summary>
public sealed class BindingErrorTraceListener : TraceListener
{
    private readonly StringBuilder _buffer = new();

    /// <summary>Registra el listener en la fuente de trazas de enlace de WPF.</summary>
    public static void Register()
    {
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(new BindingErrorTraceListener());
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
    }

    /// <inheritdoc />
    public override void Write(string? message) => _buffer.Append(message);

    /// <inheritdoc />
    public override void WriteLine(string? message)
    {
        _buffer.Append(message);
        Serilog.Log.Warning("Error de enlace WPF: {BindingError}", _buffer.ToString());
        _buffer.Clear();
    }
}
#endif
