using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Infrastructure.Instruments.Serial;

/// <summary>
/// Línea serie de texto (ASCII) con un equipo. <see cref="WriteLine"/> y <see cref="ReadLine"/> pueden llamarse desde
/// hilos distintos (un hilo lector y quien envía los comandos), pero cada una desde un solo hilo a la vez. Los fallos de
/// E/S (USB desenchufado, puerto cerrado) se lanzan como
/// <see cref="Application.Instruments.InstrumentException"/> de tipo <c>Communication</c>.
/// </summary>
public interface ISerialLineTransport : IDisposable
{
    /// <summary>Puerto abierto (p. ej. «COM5»).</summary>
    string PortName { get; }

    /// <summary><c>true</c> mientras el puerto está abierto y usable.</summary>
    bool IsOpen { get; }

    /// <summary>Envía una línea (se añade <c>\n</c>, el fin de línea que acepta el contador).</summary>
    /// <param name="line">Texto sin fin de línea.</param>
    void WriteLine(string line);

    /// <summary>Lee una línea completa (sin <c>\r\n</c>).</summary>
    /// <param name="timeout">Tiempo máximo de espera.</param>
    /// <returns>La línea, o <c>null</c> si no llegó ninguna a tiempo (no es un error).</returns>
    string? ReadLine(TimeSpan timeout);

    /// <summary>Cierra el puerto (idempotente).</summary>
    void Close();
}

/// <summary>
/// Busca puertos y abre líneas serie. Implementaciones: <see cref="SerialPortLineTransportFactory"/> (System.IO.Ports) y
/// el simulador del contador FPGA. <b>Ninguna abre un puerto de <see cref="ForbiddenSerialPorts"/></b>: es lo primero que
/// comprueba <see cref="Open"/>, antes de tocar el sistema.
/// </summary>
public interface ISerialLineTransportFactory
{
    /// <summary><c>true</c> si es un simulador (la UI lo rotula «MODO SIMULACIÓN»).</summary>
    bool IsSimulated { get; }

    /// <summary>Puertos disponibles, ya sin los prohibidos. No abre ningún puerto.</summary>
    /// <returns>Puertos.</returns>
    IReadOnlyList<SerialPortCandidate> FindPorts();

    /// <summary>Abre el puerto (115200 8N1, sin control de flujo, ASCII, DTR/RTS apagados) y vacía el búfer de entrada.</summary>
    /// <param name="portName">Puerto.</param>
    /// <returns>Línea abierta.</returns>
    /// <exception cref="Application.Instruments.InstrumentException">
    /// Puerto prohibido (<c>InvalidState</c>, sin tocar el sistema), inexistente (<c>NotFound</c>) o en uso (<c>Communication</c>).
    /// </exception>
    ISerialLineTransport Open(string portName);
}
