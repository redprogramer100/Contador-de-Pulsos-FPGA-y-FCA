namespace ElectronicaLab.Application.Instruments;

/// <summary>Entrada del contador. El número coincide con el canal SCPI (<c>(@1)</c> = A, <c>(@2)</c> = B).</summary>
public enum CounterInput
{
    /// <summary>Entrada A (por defecto: patrón).</summary>
    A = 1,

    /// <summary>Entrada B (por defecto: IBP).</summary>
    B = 2,
}

/// <summary>Rango de la señal que llega a la entrada; decide la atenuación.</summary>
public enum SignalRange
{
    /// <summary>Señal de 0–5 V: atenuación 1x (nivel de disparo ±5 V).</summary>
    ZeroToFiveVolts,

    /// <summary>Señal de 0–12 V: atenuación 10x automática (nivel de disparo ±50 V).</summary>
    ZeroToTwelveVolts,
}

/// <summary>Impedancia de entrada.</summary>
public enum InputImpedance
{
    /// <summary>1 MΩ (recomendada para salidas lógicas de 0–5 V).</summary>
    OneMegaohm,

    /// <summary>50 Ω (solo con advertencia: más de 12 Vrms daña la entrada).</summary>
    FiftyOhm,
}

/// <summary>Acoplamiento de entrada.</summary>
public enum InputCoupling
{
    /// <summary>Continua (necesaria para señales cuadradas unipolares de baja frecuencia).</summary>
    DC,

    /// <summary>Alterna.</summary>
    AC,
}

/// <summary>Flanco de disparo.</summary>
public enum TriggerSlope
{
    /// <summary>Flanco de subida.</summary>
    Positive,

    /// <summary>Flanco de bajada.</summary>
    Negative,
}

/// <summary>Modo en que queda armado el contador.</summary>
public enum Fca3100Mode
{
    /// <summary>Totalizar A y B a la vez con compuerta manual (<c>TOT:GATE ON|OFF</c>).</summary>
    Totalize,

    /// <summary>Frecuencia de un canal con apertura fija.</summary>
    Frequency,
}

/// <summary>Estado de la conexión con el instrumento.</summary>
public enum InstrumentConnectionState
{
    /// <summary>Sin conexión.</summary>
    Disconnected,

    /// <summary>Abriendo la sesión VISA.</summary>
    Connecting,

    /// <summary>Sesión abierta e identidad leída.</summary>
    Connected,

    /// <summary>Configuración aplicada y equipo listo para contar o medir.</summary>
    Armed,

    /// <summary>Falla de comunicación o de configuración (ver <see cref="IFca3100Client.LastError"/>).</summary>
    Error,
}

/// <summary>Tipo de falla del instrumento, para elegir el mensaje al usuario.</summary>
public enum InstrumentErrorKind
{
    /// <summary>VISA no está instalado o no es compatible (falta <c>visa64.dll</c>).</summary>
    DriverMissing,

    /// <summary>No se encontró el recurso VISA indicado.</summary>
    NotFound,

    /// <summary>El equipo no respondió a tiempo.</summary>
    Timeout,

    /// <summary>Error de entrada/salida en el bus.</summary>
    Communication,

    /// <summary>El equipo rechazó un comando (<c>SYST:ERR?</c> distinto de 0).</summary>
    InstrumentRejected,

    /// <summary>La respuesta no tiene el formato esperado.</summary>
    InvalidResponse,

    /// <summary>La operación no es válida en el estado actual (p. ej. sin conectar).</summary>
    InvalidState,
}

/// <summary>Falla de comunicación o de configuración con un instrumento. El mensaje es apto para el usuario.</summary>
public sealed class InstrumentException : Exception
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="kind">Tipo de falla.</param>
    /// <param name="message">Mensaje claro en español.</param>
    /// <param name="innerException">Causa técnica (solo para el log).</param>
    public InstrumentException(InstrumentErrorKind kind, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
    }

    /// <summary>Crea la excepción (constructor estándar).</summary>
    public InstrumentException()
        : this(InstrumentErrorKind.Communication, "Falla de comunicación con el instrumento.")
    {
    }

    /// <summary>Crea la excepción (constructor estándar).</summary>
    /// <param name="message">Mensaje.</param>
    public InstrumentException(string message)
        : this(InstrumentErrorKind.Communication, message)
    {
    }

    /// <summary>Crea la excepción (constructor estándar).</summary>
    /// <param name="message">Mensaje.</param>
    /// <param name="innerException">Causa.</param>
    public InstrumentException(string message, Exception innerException)
        : this(InstrumentErrorKind.Communication, message, innerException)
    {
    }

    /// <summary>Tipo de falla.</summary>
    public InstrumentErrorKind Kind { get; }
}

/// <summary>Configuración de una entrada del contador.</summary>
/// <param name="Role">Rótulo para el usuario ("Patrón", "IBP").</param>
/// <param name="Range">Rango de la señal (decide la atenuación).</param>
/// <param name="Impedance">Impedancia.</param>
/// <param name="Coupling">Acoplamiento.</param>
/// <param name="TriggerLevelVolts">Nivel de disparo manual [V].</param>
/// <param name="Slope">Flanco.</param>
/// <param name="AnalogFilter">Filtro paso bajo analógico de 100 kHz.</param>
/// <param name="DigitalFilter">Filtro digital.</param>
/// <param name="DigitalFilterMaxHz">Frecuencia máxima esperada [Hz] (corte del filtro digital).</param>
public sealed record ChannelInputSettings(
    string Role,
    SignalRange Range,
    InputImpedance Impedance,
    InputCoupling Coupling,
    double TriggerLevelVolts,
    TriggerSlope Slope,
    bool AnalogFilter,
    bool DigitalFilter,
    double DigitalFilterMaxHz)
{
    /// <summary>Atenuación que corresponde al rango: 1 (0–5 V) o 10 (0–12 V).</summary>
    public int Attenuation => Range == SignalRange.ZeroToTwelveVolts ? 10 : 1;

    /// <summary>Límite del nivel de disparo según la atenuación: ±5 V en 1x, ±50 V en 10x.</summary>
    public double TriggerLevelLimitVolts => Attenuation == 10 ? 50 : 5;

    /// <summary>Configuración por defecto para una salida lógica de 0–5 V.</summary>
    /// <param name="role">Rótulo.</param>
    /// <returns>1 MΩ, DC, 1x, 2,5 V, flanco positivo, filtros apagados.</returns>
    public static ChannelInputSettings DefaultFor(string role) => new(
        role, SignalRange.ZeroToFiveVolts, InputImpedance.OneMegaohm, InputCoupling.DC, 2.5, TriggerSlope.Positive, false, false, 10_000);
}

/// <summary>Configuración completa del FCA3100 (se guarda en <c>fca3100.json</c>).</summary>
/// <param name="ChannelA">Entrada A.</param>
/// <param name="ChannelB">Entrada B.</param>
/// <param name="Mode">Modo de armado.</param>
/// <param name="FrequencyInput">Canal medido en modo frecuencia.</param>
/// <param name="ApertureSeconds">Apertura (tiempo de medida) en modo frecuencia [s].</param>
/// <param name="LastResource">Último recurso VISA usado (para reconectar).</param>
public sealed record Fca3100Settings(
    ChannelInputSettings ChannelA,
    ChannelInputSettings ChannelB,
    Fca3100Mode Mode,
    CounterInput FrequencyInput,
    double ApertureSeconds,
    string? LastResource)
{
    /// <summary>Apertura mínima del FCA3100 [s] (20 ns).</summary>
    public const double MinApertureSeconds = 20e-9;

    /// <summary>Apertura máxima del FCA3100 [s].</summary>
    public const double MaxApertureSeconds = 1000;

    /// <summary>Rótulo por defecto del canal A.</summary>
    public const string ReferenceRole = "Patrón";

    /// <summary>Rótulo por defecto del canal B.</summary>
    public const string UnderTestRole = "IBP";

    /// <summary>Configuración por defecto para señales cuadradas de 0–5 V: A = patrón, B = IBP, conteo, apertura 0,1 s.</summary>
    public static Fca3100Settings Default { get; } = new(
        ChannelInputSettings.DefaultFor(ReferenceRole),
        ChannelInputSettings.DefaultFor(UnderTestRole),
        Fca3100Mode.Totalize,
        CounterInput.A,
        0.1,
        null);

    /// <summary>Configuración de una entrada.</summary>
    /// <param name="input">Entrada.</param>
    /// <returns>Configuración.</returns>
    public ChannelInputSettings For(CounterInput input) => input == CounterInput.A ? ChannelA : ChannelB;
}

/// <summary>Identidad devuelta por <c>*IDN?</c>.</summary>
/// <param name="Manufacturer">Fabricante.</param>
/// <param name="Model">Modelo.</param>
/// <param name="SerialNumber">Número de serie.</param>
/// <param name="Firmware">Versión de firmware.</param>
public sealed record InstrumentIdentity(string Manufacturer, string Model, string SerialNumber, string Firmware)
{
    /// <summary>Interpreta la respuesta de <c>*IDN?</c> ("fabricante,modelo,serie,firmware").</summary>
    /// <param name="response">Respuesta.</param>
    /// <returns>Identidad.</returns>
    /// <exception cref="InstrumentException">Si no tiene cuatro campos.</exception>
    public static InstrumentIdentity Parse(string response)
    {
        string[] parts = (response ?? string.Empty).Trim().Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 4 || string.IsNullOrEmpty(parts[0]) || string.IsNullOrEmpty(parts[1]))
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidResponse, "El equipo no respondió a *IDN? con el formato esperado.");
        }

        return new InstrumentIdentity(parts[0], parts[1], parts[2], string.Join(",", parts[3..]));
    }
}

/// <summary>Resultado de la lectura de prueba.</summary>
/// <param name="Mode">Modo en que se leyó.</param>
/// <param name="PulsesA">Pulsos de A (conteo).</param>
/// <param name="PulsesB">Pulsos de B (conteo).</param>
/// <param name="FrequencyHz">Frecuencia (modo frecuencia).</param>
/// <param name="FrequencyInput">Canal medido (modo frecuencia).</param>
/// <param name="Duration">Compuerta (conteo) o apertura (frecuencia).</param>
public sealed record Fca3100TestReading(
    Fca3100Mode Mode, long? PulsesA, long? PulsesB, double? FrequencyHz, CounterInput? FrequencyInput, TimeSpan Duration);

/// <summary>Pulsos acumulados en A y B con la compuerta de totalizado abierta (lectura en vivo, informativa).</summary>
/// <param name="PulsesA">Pulsos de A (patrón).</param>
/// <param name="PulsesB">Pulsos de B (IBP).</param>
public sealed record Fca3100Counts(long PulsesA, long PulsesB);

/// <summary>Resultado de un ciclo de compuerta: pulsos finales de A y B y tiempo real que estuvo abierta.</summary>
/// <param name="PulsesA">Pulsos de A (patrón).</param>
/// <param name="PulsesB">Pulsos de B (IBP).</param>
/// <param name="Duration">Tiempo entre <c>TOT:GATE ON</c> y <c>TOT:GATE OFF</c>, medido con el reloj del PC.</param>
public sealed record Fca3100GateResult(long PulsesA, long PulsesB, TimeSpan Duration);

/// <summary>Sentido de una línea del registro SCPI.</summary>
public enum ScpiDirection
{
    /// <summary>Comando enviado.</summary>
    Sent,

    /// <summary>Respuesta recibida.</summary>
    Received,

    /// <summary>Error o aviso.</summary>
    Error,

    /// <summary>Información (conexión, desconexión).</summary>
    Info,
}

/// <summary>Línea del registro de comandos y respuestas.</summary>
/// <param name="Timestamp">Momento.</param>
/// <param name="Direction">Sentido.</param>
/// <param name="Text">Texto (truncado si es largo).</param>
public sealed record ScpiLogEntry(DateTimeOffset Timestamp, ScpiDirection Direction, string Text);

/// <summary>
/// Cliente del contador Tektronix FCA3100 (USBTMC/VISA, SCPI). Serializa las operaciones: nunca hay dos comandos a la vez.
/// El asistente de calibración lo usa a través de <c>Fca3100PulseCounter</c> y del orquestador de filas (ADR 0012).
/// </summary>
public interface IFca3100Client : IAsyncDisposable, IDisposable
{
    /// <summary>Estado actual.</summary>
    InstrumentConnectionState State { get; }

    /// <summary>Identidad del equipo conectado, o <c>null</c>.</summary>
    InstrumentIdentity? Identity { get; }

    /// <summary>Recurso VISA abierto, o <c>null</c>.</summary>
    string? ResourceName { get; }

    /// <summary>Última configuración armada, o <c>null</c>.</summary>
    Fca3100Settings? ArmedSettings { get; }

    /// <summary>Último error para mostrar, o <c>null</c>.</summary>
    string? LastError { get; }

    /// <summary><c>true</c> si se usa el transporte simulado (no hay equipo real).</summary>
    bool IsSimulated { get; }

    /// <summary>Cambio de <see cref="State"/> (puede llegar desde un hilo de fondo).</summary>
    event EventHandler? StateChanged;

    /// <summary>Comando enviado o respuesta recibida (puede llegar desde un hilo de fondo).</summary>
    event EventHandler<ScpiLogEntry>? CommandLogged;

    /// <summary>Busca instrumentos Tektronix (USB, VID 0x0699).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Recursos VISA.</returns>
    Task<IReadOnlyList<string>> FindInstrumentsAsync(CancellationToken cancellationToken = default);

    /// <summary>Abre la sesión, limpia el estado (<c>*CLS</c>) y lee <c>*IDN?</c>. Reintenta con espera creciente.</summary>
    /// <param name="resourceName">Recurso VISA.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Identidad.</returns>
    Task<InstrumentIdentity> ConnectAsync(string resourceName, CancellationToken cancellationToken = default);

    /// <summary>Cierra la compuerta si estaba abierta, devuelve el panel frontal y cierra la sesión.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    Task DisconnectAsync(CancellationToken cancellationToken = default);

    /// <summary>Aplica la configuración de entradas, comprueba <c>SYST:ERR?</c> y deja el equipo armado en el modo elegido.</summary>
    /// <param name="settings">Configuración validada.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task ArmAsync(Fca3100Settings settings, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lectura de prueba: en conteo abre la compuerta 1 s, lee A y B, la cierra y vuelve a armar (registros a cero);
    /// en frecuencia hace una sola lectura.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Lectura.</returns>
    Task<Fca3100TestReading> TestReadAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Empieza un ciclo de conteo: deja el equipo en totalizado A+B con los registros a cero (vuelve a aplicar la
    /// configuración armada) y abre la compuerta (<c>TOT:GATE ON</c>). Requiere el equipo armado.
    /// </summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="InstrumentException">Si no está armado o falla la comunicación.</exception>
    Task OpenGateAsync(CancellationToken cancellationToken = default);

    /// <summary>Lee los pulsos acumulados sin detener el conteo (<c>FETC:ARR? -1</c>). Solo con la compuerta abierta.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Pulsos de A y B hasta el momento.</returns>
    /// <exception cref="InstrumentException">Si la compuerta no está abierta o falla la comunicación.</exception>
    Task<Fca3100Counts> ReadCountsAsync(CancellationToken cancellationToken = default);

    /// <summary>Cierra la compuerta (<c>TOT:GATE OFF</c>) y hace la lectura final de A y B.</summary>
    /// <param name="cancellationToken">Cancelación (una vez enviado el cierre ya no se interrumpe).</param>
    /// <returns>Pulsos finales y tiempo real de compuerta.</returns>
    /// <exception cref="InstrumentException">Si la compuerta no está abierta o falla la comunicación.</exception>
    Task<Fca3100GateResult> CloseGateAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Mide la frecuencia de un canal: cambia a modo frecuencia (con la apertura de la configuración armada), hace una
    /// lectura y vuelve a dejar el equipo en conteo A+B con la compuerta cerrada. Requiere el equipo armado y la compuerta cerrada.
    /// </summary>
    /// <param name="input">Canal a medir.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Frecuencia [Hz], o <c>null</c> si no hay señal en ese canal.</returns>
    /// <exception cref="InstrumentException">Si no está armado o falla la comunicación.</exception>
    Task<double?> MeasureFrequencyAsync(CounterInput input, CancellationToken cancellationToken = default);
}

/// <summary>Persistencia de la configuración del FCA3100 (JSON en la carpeta de datos).</summary>
public interface IFca3100SettingsStore
{
    /// <summary>Lee la configuración; si no existe o no es válida devuelve <see cref="Fca3100Settings.Default"/>.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Configuración.</returns>
    Task<Fca3100Settings> LoadAsync(CancellationToken cancellationToken = default);

    /// <summary>Guarda la configuración.</summary>
    /// <param name="settings">Configuración.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    Task SaveAsync(Fca3100Settings settings, CancellationToken cancellationToken = default);
}
