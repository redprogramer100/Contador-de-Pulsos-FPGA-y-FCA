using System.Globalization;

namespace ElectronicaLab.Application.Instruments.Fpga;

// Contratos del ADR 0012 para el contador FPGA (IBMETRO, CONTADOR-FPGA, EP2C5T144). Protocolo: guía del proyecto del
// contador (docs/guia_programa_csharp.md, firmware v1.3). Solo tipos e interfaces, salvo la lista negra de puertos, que es
// una regla de seguridad fija y por eso vive en el código (no en la configuración).

/// <summary>
/// Puertos serie que la app <b>nunca</b> abre, en ningún modo. COM11 es la CNC del laboratorio: abrirlo puede enviarle
/// bytes y bloquearla. La lista es fija en el código a propósito: no hay opción de configuración para quitarla.
/// La comprueban la búsqueda de puertos (no los ofrece), el cliente del FPGA (rechaza conectar) y la fábrica del
/// transporte serie (última barrera antes de <c>SerialPort.Open</c>).
/// </summary>
public static class ForbiddenSerialPorts
{
    /// <summary>Mensaje para el usuario cuando se intenta usar un puerto prohibido.</summary>
    public const string Message = "El puerto COM11 es la CNC del laboratorio y la app no lo abre nunca. Elige el puerto del contador FPGA (USB Serial Port, FT232R).";

    /// <summary>Números de los puertos COM prohibidos.</summary>
    public static IReadOnlyList<int> PortNumbers { get; } = [11];

    /// <summary>
    /// <c>true</c> si el nombre corresponde a un puerto prohibido. Normaliza mayúsculas, espacios, el prefijo <c>\\.\</c> y
    /// ceros a la izquierda («com11», « COM11 », <c>\\.\COM11</c>, «COM011»). Un nombre vacío o nulo también se rechaza.
    /// </summary>
    /// <param name="portName">Nombre del puerto.</param>
    /// <returns><c>true</c> si no se debe abrir.</returns>
    public static bool IsForbidden(string? portName)
    {
        if (string.IsNullOrWhiteSpace(portName))
        {
            return true;
        }

        string name = portName.Trim();
        if (name.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            name = name[4..];
        }

        if (!name.StartsWith("COM", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return int.TryParse(name.AsSpan(3).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && PortNumbers.Contains(number);
    }
}

/// <summary>Flanco que cuenta un canal (<c>CH:EDGE n R|F|B|O</c>).</summary>
public enum FpgaEdge
{
    /// <summary>Subida (<c>R</c>, por defecto).</summary>
    Rising,

    /// <summary>Bajada (<c>F</c>).</summary>
    Falling,

    /// <summary>Ambos (<c>B</c>; duplica los pulsos: no usar en calibración).</summary>
    Both,

    /// <summary>Apagado (<c>O</c>).</summary>
    Off,
}

/// <summary>Posición del selector del contador (<c>!MODO</c>, campo <c>MODO</c> de <c>STAT?</c>).</summary>
public enum FpgaMode
{
    /// <summary>Aún no se sabe (antes del primer <c>STAT?</c>).</summary>
    Unknown,

    /// <summary>Controlado por la UART: la app puede medir.</summary>
    Auto,

    /// <summary>Controlado con los botones: <c>GATE</c> responde <c>ERR 3</c>; la app no puede medir.</summary>
    Manual,
}

/// <summary>Estado de la medición en el FPGA (campo <c>EST</c> de <c>STAT?</c>).</summary>
public enum FpgaMeasurementState
{
    /// <summary>Sin medir.</summary>
    Idle,

    /// <summary>Esperando el retardo de compuerta.</summary>
    Armed,

    /// <summary>Contando.</summary>
    Counting,

    /// <summary>Medición cerrada.</summary>
    Finished,
}

/// <summary>Bits de alarma del FPGA (<c>ALM?</c>, <c>!ALM</c>; se mantienen hasta <c>ALM:CLR</c>).</summary>
[Flags]
public enum FpgaAlarms
{
    /// <summary>Sin alarmas.</summary>
    None = 0,

    /// <summary>Bit 0: desborde de un contador (2^40). Invalida la fila.</summary>
    CounterOverflow = 1 << 0,

    /// <summary>Bit 1: pérdida de señal en un canal activo mientras contaba. Aviso en la fila (no la invalida).</summary>
    SignalLoss = 1 << 1,

    /// <summary>Bit 2: error de trama o desborde en la recepción UART. Aviso.</summary>
    UartReceiveError = 1 << 2,

    /// <summary>Bit 3: comando inválido recibido. Aviso.</summary>
    InvalidCommand = 1 << 3,

    /// <summary>Bit 4: búfer de transmisión lleno. Aviso.</summary>
    TransmitBufferFull = 1 << 4,

    /// <summary>Bit 5: el PLL de 100 MHz perdió el enganche. Invalida la fila.</summary>
    PllUnlocked = 1 << 5,
}

/// <summary>Código de <c>ERR n</c> del FPGA.</summary>
public enum FpgaErrorCode
{
    /// <summary><c>ERR 1</c>: comando desconocido.</summary>
    UnknownCommand = 1,

    /// <summary><c>ERR 2</c>: argumento inválido.</summary>
    InvalidArgument = 2,

    /// <summary><c>ERR 3</c>: no se permite en modo manual.</summary>
    ManualMode = 3,

    /// <summary><c>ERR 4</c>: ocupado (medición en curso).</summary>
    Busy = 4,

    /// <summary><c>ERR 5</c>: línea demasiado larga.</summary>
    LineTooLong = 5,
}

/// <summary>Configuración de un canal del FPGA.</summary>
/// <param name="Channel">Canal lógico (1..4).</param>
/// <param name="Role">Rótulo («Patrón», «IBP»).</param>
/// <param name="Source">Fuente física (<c>CH:SRC n 0..11</c>): 1 = BNC1 a 5 V, 3 = BNC2 a 5 V.</param>
/// <param name="Edge">Flanco.</param>
/// <param name="FilterCycles">
/// Filtro de ruido (<c>CH:FILT n 0..255</c>, ciclos de 10 ns; ver <see cref="FpgaNoiseFilter"/>). La placa NO lo guarda: vuelve
/// a 0 al apagarla y con <c>*RST</c>, por eso la app lo reenvía al conectar y al preparar cada fila si no coincide.
/// </param>
public sealed record FpgaChannelSettings(int Channel, string Role, int Source, FpgaEdge Edge, int FilterCycles);

/// <summary>Configuración del contador FPGA (se guarda en <c>fpga.json</c>, en la carpeta de datos).</summary>
/// <param name="Reference">Canal del patrón (por defecto C1, BNC1 a 5 V).</param>
/// <param name="UnderTest">Canal del IBP (por defecto C2, BNC2 a 5 V).</param>
/// <param name="FrequencyGateMilliseconds">Ventana de frecuencia (<c>FREQ:GATE</c>, 1..40000 ms).</param>
/// <param name="TimeBaseCorrectionPpm">
/// Corrección de la base de tiempo [ppm]: tiempo corregido = tiempo del FPGA·(1 + ppm·10⁻⁶) y frecuencia corregida =
/// frecuencia del FPGA / (1 + ppm·10⁻⁶). Por defecto 0 (se usa el tiempo tal como lo da el equipo).
/// </param>
/// <param name="ValidationTolerancePpm">Tolerancia de la validación FPGA frente al FCA3100 [ppm] (información secundaria).</param>
/// <param name="LastPortName">Último puerto usado (para reconectar), o <c>null</c>.</param>
public sealed record FpgaCounterSettings(
    FpgaChannelSettings Reference,
    FpgaChannelSettings UnderTest,
    int FrequencyGateMilliseconds,
    double TimeBaseCorrectionPpm,
    double ValidationTolerancePpm,
    string? LastPortName)
{
    /// <summary>Límite del factor de corrección [ppm] (±1000 ppm = ±0,1 %; un cristal sano está muy por debajo).</summary>
    public const double MaxCorrectionPpm = 1000;

    /// <summary>
    /// Configuración por defecto: C1 = patrón (BNC1 5 V), C2 = IBP (BNC2 5 V), flanco de subida, filtro de ruido de 200 ns
    /// (20 ciclos, recomendado por la guía v1.3 §3.5 para los BNC con ruido), ventana 1 s, 0 ppm. Solo se usa si no hay un
    /// <c>fpga.json</c> guardado: lo guardado se respeta tal cual (no se migra el filtro).
    /// </summary>
    public static FpgaCounterSettings Default { get; } = new(
        new FpgaChannelSettings(1, Fca3100Settings.ReferenceRole, FpgaBoardDescriptions.FirmwareDefaultChannel1Source, FpgaEdge.Rising, FpgaNoiseFilter.RecommendedCycles),
        new FpgaChannelSettings(2, Fca3100Settings.UnderTestRole, FpgaBoardDescriptions.FirmwareDefaultChannel2Source, FpgaEdge.Rising, FpgaNoiseFilter.RecommendedCycles),
        1000,
        0,
        50,
        null);
}

/// <summary>Conteo coherente de los 4 canales (<c>CNT</c>, <c>FIN</c> o <c>!FIN</c>).</summary>
/// <param name="ElapsedSeconds">Tiempo del equipo [s] con 9 decimales exactos (sin corregir).</param>
/// <param name="Channel1">Pulsos de C1.</param>
/// <param name="Channel2">Pulsos de C2.</param>
/// <param name="Channel3">Pulsos de C3.</param>
/// <param name="Channel4">Pulsos de C4.</param>
public sealed record FpgaCounts(decimal ElapsedSeconds, long Channel1, long Channel2, long Channel3, long Channel4);

/// <summary>Frecuencia recíproca de un canal (<c>FRQn=&lt;f&gt; N=&lt;n&gt; M=&lt;m&gt;</c> o <c>FRQn=NAN</c>).</summary>
/// <param name="Channel">Canal.</param>
/// <param name="Hz">Frecuencia sin corregir [Hz], o <c>null</c> si <c>NAN</c> (menos de 2 flancos).</param>
/// <param name="Edges">N = flancos − 1, o <c>null</c>.</param>
/// <param name="Cycles">M = ciclos de 10 ns entre el primer y el último flanco, o <c>null</c>.</param>
public sealed record FpgaFrequency(int Channel, double? Hz, long? Edges, long? Cycles);

/// <summary>Estado leído con <c>STAT?</c>.</summary>
/// <param name="State">Estado de la medición.</param>
/// <param name="Mode">Selector AUTO/MAN.</param>
/// <param name="ActiveChannels">Canales activos.</param>
/// <param name="ElapsedSeconds">Tiempo transcurrido [s].</param>
/// <param name="RemainingMilliseconds">Lo que falta para cerrar la compuerta [ms].</param>
/// <param name="Alarms">Alarmas.</param>
public sealed record FpgaStatus(FpgaMeasurementState State, FpgaMode Mode, IReadOnlyList<int> ActiveChannels, decimal ElapsedSeconds, long RemainingMilliseconds, FpgaAlarms Alarms);

/// <summary>Puerto serie que se ofrece al usuario (nunca incluye los de <see cref="ForbiddenSerialPorts"/>).</summary>
/// <param name="PortName">Nombre («COM5»).</param>
/// <param name="Description">Descripción («USB Serial Port (FT232R)»), o <c>null</c>.</param>
/// <param name="IsFtdiCounterCandidate"><c>true</c> si es un FT232RL (VID 0403, PID 6001): se muestra primero.</param>
public sealed record SerialPortCandidate(string PortName, string? Description, bool IsFtdiCounterCandidate);

/// <summary>
/// Cliente del contador FPGA por puerto serie (115200 8N1, ASCII, envío terminado en <c>\n</c>, respuestas en <c>\r\n</c>).
/// Implementación en Infrastructure (<c>FpgaCounterClient</c>): un solo hilo lector que separa respuestas de mensajes
/// espontáneos (<c>!FIN</c>, <c>!WARN</c>, <c>!ALM</c>, <c>!MODO</c>) y un comando a la vez. Nunca abre un puerto de
/// <see cref="ForbiddenSerialPorts"/>.
/// </summary>
public interface IFpgaCounterClient : IAsyncDisposable, IDisposable
{
    /// <summary>Respuesta esperada a <c>*IDN?</c> (se compara el fabricante y el modelo).</summary>
    const string ExpectedIdentity = "IBMETRO,CONTADOR-FPGA,EP2C5T144,1.0";

    /// <summary>Estado de la conexión.</summary>
    InstrumentConnectionState State { get; }

    /// <summary>Identidad leída con <c>*IDN?</c>, o <c>null</c>.</summary>
    InstrumentIdentity? Identity { get; }

    /// <summary>Puerto abierto, o <c>null</c>.</summary>
    string? PortName { get; }

    /// <summary>Configuración aplicada al conectar, o <c>null</c>.</summary>
    FpgaCounterSettings? AppliedSettings { get; }

    /// <summary>Último modo conocido del selector.</summary>
    FpgaMode Mode { get; }

    /// <summary>Alarmas activas conocidas (desde el último <c>ALM:CLR</c>).</summary>
    FpgaAlarms Alarms { get; }

    /// <summary>Último error para mostrar, o <c>null</c>.</summary>
    string? LastError { get; }

    /// <summary>
    /// <c>true</c> mientras hay una compuerta abierta por la app (<c>GATE</c> aceptado y aún sin <c>!FIN</c>, <c>CLR</c> ni
    /// paso a MANUAL). Con ella abierta no se cambia la configuración de los canales.
    /// </summary>
    bool IsGateOpen { get; }

    /// <summary><c>true</c> si se usa el transporte simulado.</summary>
    bool IsSimulated { get; }

    /// <summary>Cambio de estado, modo o alarmas (puede llegar desde un hilo de fondo).</summary>
    event EventHandler? StateChanged;

    /// <summary>Comando enviado, respuesta o mensaje espontáneo recibido (puede llegar desde un hilo de fondo).</summary>
    event EventHandler<ScpiLogEntry>? CommandLogged;

    /// <summary>Puertos serie disponibles, sin los prohibidos; primero los FT232RL (VID 0403, PID 6001).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Puertos.</returns>
    Task<IReadOnlyList<SerialPortCandidate>> FindPortsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Abre el puerto, comprueba <c>*IDN?</c>, aplica la configuración (<c>CH:SRC</c>, <c>CH:EDGE</c>, <c>CH:FILT</c>,
    /// <c>FREQ:GATE</c>) y lee <c>STAT?</c>. Si la identidad no es la del contador, cierra el puerto sin enviar nada más.
    /// Reintenta con espera creciente ante fallos de comunicación.
    /// </summary>
    /// <param name="portName">Puerto (no puede ser uno de <see cref="ForbiddenSerialPorts"/>).</param>
    /// <param name="settings">Configuración validada.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Identidad.</returns>
    /// <exception cref="InstrumentException">Puerto prohibido (<see cref="InstrumentErrorKind.InvalidState"/>), sin respuesta, identidad distinta.</exception>
    Task<InstrumentIdentity> ConnectAsync(string portName, FpgaCounterSettings settings, CancellationToken cancellationToken = default);

    /// <summary>Cancela una medición en curso (<c>CLR</c>) y cierra el puerto.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Vuelve a aplicar la configuración (tras cambiarla o tras un apagado de la placa): <c>CH:SRC</c>, <c>CH:EDGE</c>,
    /// <c>CH:FILT</c> y <c>FREQ:GATE</c>. La app nunca envía <c>*RST</c> al contador; si algún día lo hiciera, debe llamar a
    /// este método justo después, porque <c>*RST</c> pone el filtro a 0.
    /// </summary>
    /// <param name="settings">Configuración validada.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task ApplySettingsAsync(FpgaCounterSettings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Diagnóstico: configura UN canal (<c>CH:SRC</c>, <c>CH:EDGE</c>, <c>CH:FILT</c>) sin cambiar
    /// <see cref="AppliedSettings"/> ni exigir que el patrón y el IBP usen entradas distintas (la prueba del filtro pone los
    /// dos en la misma). Quien lo usa debe restaurar después con <see cref="ApplySettingsAsync"/>.
    /// </summary>
    /// <param name="channel">Configuración del canal (rangos del firmware).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="InstrumentException">Fuera de rango, compuerta abierta o falla de comunicación.</exception>
    Task ApplyChannelAsync(FpgaChannelSettings channel, CancellationToken cancellationToken = default);

    /// <summary>Lee el estado (<c>STAT?</c>) y actualiza <see cref="Mode"/> y <see cref="Alarms"/>.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Estado.</returns>
    Task<FpgaStatus> ReadStatusAsync(CancellationToken cancellationToken = default);

    /// <summary>Pone los conteos a cero (<c>CLR</c>) y borra las alarmas (<c>ALM:CLR</c>).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task ClearAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Abre una compuerta exacta de <paramref name="milliseconds"/> en los canales del patrón y del IBP
    /// (<c>GATE &lt;ms&gt; 1,2</c>). Antes de enviar, deja preparada la espera del <c>!FIN</c> para no perderlo si llega
    /// pronto. Devuelve el timestamp del PC tomado justo después de escribir el comando y el tiempo hasta el <c>OK</c>.
    /// </summary>
    /// <param name="milliseconds">Duración (1 .. 2 592 000 000).</param>
    /// <param name="cancellationToken">Cancelación (antes de enviar).</param>
    /// <returns>Timestamp de envío y latencia de la confirmación.</returns>
    /// <exception cref="InstrumentException"><c>ERR 3</c> (modo manual), <c>ERR 4</c> (ocupado) o falla de comunicación.</exception>
    Task<(long SentTimestamp, TimeSpan AcknowledgeLatency)> StartGateAsync(long milliseconds, CancellationToken cancellationToken = default);

    /// <summary>Conteo coherente en vivo (<c>COUNT?</c>). No consultar más de una vez cada 100 ms.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Conteo.</returns>
    Task<FpgaCounts> ReadCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Espera el <c>!FIN</c> de la compuerta abierta con <see cref="StartGateAsync"/>. Si se perdió (p. ej. reconexión),
    /// lo recupera con <c>FINAL?</c> cuando <c>STAT?</c> dice <c>EST=FIN</c>.
    /// </summary>
    /// <param name="timeout">Tiempo máximo (T + margen).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Conteo final exacto y alarmas aparecidas durante la compuerta.</returns>
    /// <exception cref="InstrumentException">Sin <c>!FIN</c> a tiempo, cambio a modo manual o falla de comunicación.</exception>
    Task<(FpgaCounts Final, FpgaAlarms Alarms)> WaitForGateEndAsync(TimeSpan timeout, CancellationToken cancellationToken = default);

    /// <summary>
    /// Configuración que tiene ahora un canal en la placa (<c>CH? n</c>). Sirve para detectar que la placa se apagó y volvió
    /// a la configuración de encendido (v1.3: CH1 = 1, CH2 = 3, filtro 0), y para mostrar el estado de la placa.
    /// </summary>
    /// <param name="channel">Canal (1..4).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Configuración leída (el rótulo es el de la configuración aplicada, o «Cn»).</returns>
    Task<FpgaChannelSettings> ReadChannelAsync(int channel, CancellationToken cancellationToken = default);

    /// <summary>Frecuencia de la última ventana cerrada de un canal (<c>FREQ? n</c>).</summary>
    /// <param name="channel">Canal (1..4).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Frecuencia sin corregir.</returns>
    Task<FpgaFrequency> MeasureFrequencyAsync(int channel, CancellationToken cancellationToken = default);
}

/// <summary>Persistencia de la configuración del FPGA (<c>fpga.json</c> en la carpeta de datos, como <c>fca3100.json</c>).</summary>
public interface IFpgaCounterSettingsStore
{
    /// <summary>Lee la configuración; si no existe o no es válida devuelve <see cref="FpgaCounterSettings.Default"/>.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Configuración.</returns>
    Task<FpgaCounterSettings> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Guarda la configuración (escritura atómica).</summary>
    /// <param name="settings">Configuración validada.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SaveAsync(FpgaCounterSettings settings, CancellationToken cancellationToken = default);
}
