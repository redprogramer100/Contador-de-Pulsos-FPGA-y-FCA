namespace ElectronicaLab.Infrastructure.Instruments.Visa;

/// <summary>
/// Sesión de mensajes SCPI con un instrumento (USBTMC, GPIB…). Síncrona y no segura para varios hilos: quien la usa
/// serializa las llamadas. Los fallos se lanzan como <see cref="Application.Instruments.InstrumentException"/>.
/// </summary>
public interface IScpiTransport : IDisposable
{
    /// <summary>Recurso VISA abierto.</summary>
    string ResourceName { get; }

    /// <summary>Tiempo máximo de cada escritura o lectura.</summary>
    TimeSpan Timeout { get; set; }

    /// <summary>Envía un comando (se añade el terminador <c>\n</c>).</summary>
    /// <param name="command">Comando SCPI.</param>
    void Write(string command);

    /// <summary>Lee una respuesta completa (sin el terminador).</summary>
    /// <returns>Respuesta.</returns>
    string Read();

    /// <summary>Limpia el búfer del instrumento (<c>viClear</c>) tras un tiempo de espera agotado.</summary>
    void Clear();
}

/// <summary>Busca recursos y abre sesiones. Implementaciones: VISA real (<see cref="VisaScpiTransportFactory"/>) y simulador.</summary>
public interface IScpiTransportFactory
{
    /// <summary><c>true</c> si es un simulador (la UI lo indica).</summary>
    bool IsSimulated { get; }

    /// <summary>Busca recursos con una expresión VISA (p. ej. <c>?*INSTR</c>).</summary>
    /// <param name="expression">Expresión.</param>
    /// <returns>Recursos encontrados (vacío si no hay ninguno).</returns>
    IReadOnlyList<string> FindResources(string expression);

    /// <summary>Abre una sesión.</summary>
    /// <param name="resourceName">Recurso VISA.</param>
    /// <param name="timeout">Tiempo máximo de cada operación.</param>
    /// <returns>Sesión abierta.</returns>
    IScpiTransport Open(string resourceName, TimeSpan timeout);
}
