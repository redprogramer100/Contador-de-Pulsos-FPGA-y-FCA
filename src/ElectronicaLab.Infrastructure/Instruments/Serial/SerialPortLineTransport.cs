using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Infrastructure.Instruments.Serial;

/// <summary>
/// Línea serie real con <see cref="SerialPort"/> (System.IO.Ports, MIT): 115200 baudios, 8N1, sin control de flujo, ASCII,
/// DTR y RTS apagados, recepción terminada en <c>\r\n</c> y envío terminado en <c>\n</c> (guía del contador §1).
/// Solo la crea <see cref="SerialPortLineTransportFactory"/>, después de comprobar <see cref="ForbiddenSerialPorts"/>.
/// </summary>
public sealed class SerialPortLineTransport : ISerialLineTransport
{
    /// <summary>Velocidad del contador FPGA.</summary>
    public const int BaudRate = 115200;

    private const int WriteTimeoutMilliseconds = 1000;

    private readonly SerialPort _port;
    private bool _disposed;

    private SerialPortLineTransport(SerialPort port)
    {
        _port = port;
    }

    /// <inheritdoc />
    public string PortName => _port.PortName;

    /// <inheritdoc />
    public bool IsOpen => !_disposed && _port.IsOpen;

    /// <inheritdoc />
    public void WriteLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        try
        {
            _port.Write(line + "\n");
        }
        catch (Exception ex) when (IsPortFailure(ex) || ex is TimeoutException)
        {
            throw Lost(ex);
        }
    }

    /// <inheritdoc />
    public string? ReadLine(TimeSpan timeout)
    {
        try
        {
            _port.ReadTimeout = Math.Max(1, (int)Math.Min(int.MaxValue, timeout.TotalMilliseconds));

            // ReadLine conserva en el búfer interno lo leído si se agota el tiempo: no se pierden medias líneas.
            return _port.ReadLine();
        }
        catch (TimeoutException)
        {
            return null;
        }
        catch (Exception ex) when (IsPortFailure(ex))
        {
            throw Lost(ex);
        }
    }

    /// <inheritdoc />
    public void Close() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            _port.Close();
        }
        catch (Exception ex) when (IsPortFailure(ex))
        {
            // El USB ya no está: no hay nada más que cerrar.
        }

        _port.Dispose();
    }

    /// <summary>Abre el puerto. Lo llama solo la fábrica, que ya comprobó que no está prohibido.</summary>
    /// <param name="portName">Nombre normalizado («COM5»).</param>
    /// <returns>Línea abierta.</returns>
    internal static SerialPortLineTransport OpenPort(string portName)
    {
        // Barrera redundante a propósito: aunque alguien llamara aquí sin pasar por la fábrica, COM11 no se abre.
        if (ForbiddenSerialPorts.IsForbidden(portName))
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, ForbiddenSerialPorts.Message);
        }

        var port = new SerialPort(portName, BaudRate, Parity.None, 8, StopBits.One)
        {
            Handshake = Handshake.None,
            NewLine = "\r\n",
            Encoding = Encoding.ASCII,
            ReadTimeout = 500,
            WriteTimeout = WriteTimeoutMilliseconds,
            DtrEnable = false,
            RtsEnable = false,
        };
        try
        {
            port.Open();
            port.DiscardInBuffer();
            return new SerialPortLineTransport(port);
        }
        catch (UnauthorizedAccessException ex)
        {
            port.Dispose();
            throw new InstrumentException(
                InstrumentErrorKind.Communication,
                $"El puerto {portName} está en uso por otro programa (cierra el monitor serie o el cliente de Python) y vuelve a intentar.",
                ex);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException)
        {
            port.Dispose();
            throw new InstrumentException(
                InstrumentErrorKind.NotFound,
                $"No se pudo abrir el puerto {portName}. Comprueba el cable USB del contador FPGA y que la placa esté encendida.",
                ex);
        }
    }

    private static bool IsPortFailure(Exception ex) =>
        ex is IOException or InvalidOperationException or UnauthorizedAccessException or ObjectDisposedException;

    private InstrumentException Lost(Exception ex) => new(
        InstrumentErrorKind.Communication,
        $"Se perdió la comunicación con el puerto {_port.PortName} (¿se desconectó el USB del contador FPGA?).",
        ex);
}

/// <summary>
/// Fábrica de líneas serie reales. <b>Primera instrucción de <see cref="Open"/>: rechazar los puertos de
/// <see cref="ForbiddenSerialPorts"/></b> (COM11 = CNC del laboratorio) sin tocar el sistema. Además solo acepta nombres
/// «COMn», para que no se pueda abrir ningún otro dispositivo por su ruta.
/// </summary>
public sealed partial class SerialPortLineTransportFactory : ISerialLineTransportFactory
{
    private readonly Func<string, ISerialLineTransport> _opener;
    private readonly Func<IReadOnlyList<SerialPortCandidate>> _discover;

    /// <summary>Crea la fábrica real (System.IO.Ports y registro de Windows para reconocer los FT232RL).</summary>
    public SerialPortLineTransportFactory()
        : this(SerialPortLineTransport.OpenPort, SerialPortDiscovery.Discover)
    {
    }

    /// <summary>Constructor para pruebas: permite comprobar las guardas sin abrir ningún puerto real.</summary>
    /// <param name="opener">Apertura del puerto (solo se llama con nombres válidos y permitidos).</param>
    /// <param name="discover">Búsqueda de puertos.</param>
    internal SerialPortLineTransportFactory(Func<string, ISerialLineTransport> opener, Func<IReadOnlyList<SerialPortCandidate>> discover)
    {
        _opener = opener;
        _discover = discover;
    }

    /// <inheritdoc />
    public bool IsSimulated => false;

    /// <inheritdoc />
    public IReadOnlyList<SerialPortCandidate> FindPorts() =>
        _discover().Where(port => !ForbiddenSerialPorts.IsForbidden(port.PortName)).ToList();

    /// <inheritdoc />
    public ISerialLineTransport Open(string portName)
    {
        if (ForbiddenSerialPorts.IsForbidden(portName))
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, ForbiddenSerialPorts.Message);
        }

        string name = portName.Trim().ToUpperInvariant();
        if (!ComPortName().IsMatch(name))
        {
            throw new InstrumentException(InstrumentErrorKind.NotFound, $"«{portName}» no es un nombre de puerto COM válido (ejemplo: COM5).");
        }

        return _opener(name);
    }

    [GeneratedRegex(@"^COM[1-9][0-9]{0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex ComPortName();
}
