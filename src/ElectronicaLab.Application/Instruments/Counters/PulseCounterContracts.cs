namespace ElectronicaLab.Application.Instruments.Counters;

// Contratos del ADR 0012 (dos contadores de pulsos). Solo tipos e interfaces: la lógica la implementan los agentes según
// docs/plan/dos-contadores.md. Nada de este archivo abre puertos ni habla con equipos.

/// <summary>Contador de pulsos que puede medir una fila. El valor numérico se guarda en el borrador: no cambiarlo.</summary>
public enum CounterKind
{
    /// <summary>Contador universal Tektronix FCA3100 (USB/VISA, SCPI). Canal A = patrón, B = IBP.</summary>
    Fca3100 = 1,

    /// <summary>Contador FPGA propio (IBMETRO, puerto serie FT232RL). Canal C1 = patrón, C2 = IBP.</summary>
    Fpga = 2,
}

/// <summary>Qué contadores mide la calibración (se elige en el paso 1 y queda fija al medir la primera fila).</summary>
public enum CounterSelection
{
    /// <summary>Solo el FCA3100 (comportamiento de siempre; lo que tienen los borradores del formato 1 y 2).</summary>
    Fca3100 = 1,

    /// <summary>Solo el contador FPGA.</summary>
    Fpga = 2,

    /// <summary>Los dos a la vez, con las mismas señales repartidas a ambos equipos y arranque casi simultáneo.</summary>
    Both = 3,
}

/// <summary>Momento en que se abrió la compuerta de un contador, medido con el reloj del PC (<see cref="TimeProvider"/>).</summary>
/// <param name="Counter">Contador.</param>
/// <param name="Timestamp">
/// <see cref="TimeProvider.GetTimestamp"/> tomado justo después de entregar al driver el comando de apertura
/// (<c>TOT:GATE ON</c> en el FCA3100, <c>GATE &lt;ms&gt; 1,2</c> en el FPGA). Sirve para calcular la diferencia de arranque.
/// </param>
/// <param name="StartedAt">Hora del PC de ese mismo instante (para el registro y la exportación).</param>
/// <param name="AcknowledgeLatency">Tiempo entre enviar el comando y recibir su confirmación (cota de la incertidumbre del instante).</param>
public sealed record CounterGateStart(CounterKind Counter, long Timestamp, DateTimeOffset StartedAt, TimeSpan AcknowledgeLatency);

/// <summary>Pulsos acumulados con la compuerta abierta (lectura en vivo, solo informativa).</summary>
/// <param name="ReferencePulses">Pulsos del patrón hasta ahora.</param>
/// <param name="UnderTestPulses">Pulsos del IBP hasta ahora.</param>
/// <param name="Elapsed">Tiempo transcurrido según el contador (FPGA) o el PC (FCA3100).</param>
public sealed record CounterLiveCounts(long ReferencePulses, long UnderTestPulses, TimeSpan Elapsed);

/// <summary>Resultado final de la compuerta de un contador.</summary>
/// <param name="ReferencePulses">Pulsos finales del patrón.</param>
/// <param name="UnderTestPulses">Pulsos finales del IBP.</param>
/// <param name="RawDuration">Tiempo de compuerta tal como lo da el equipo (FPGA, 9 decimales) o el reloj del PC (FCA3100).</param>
/// <param name="Duration">
/// Tiempo de compuerta que se usa en los cálculos: en el FPGA, <c>RawDuration·(1 + ppm·10⁻⁶)</c> con el factor de corrección
/// de su base de tiempo; en el FCA3100, igual a <paramref name="RawDuration"/>.
/// </param>
/// <param name="TimeBaseCorrectionPpm">Factor de corrección aplicado [ppm] (0 en el FCA3100).</param>
/// <param name="Warnings">Avisos del equipo durante la compuerta que no invalidan la fila (p. ej. «pérdida de señal»).</param>
public sealed record CounterGateResult(
    long ReferencePulses,
    long UnderTestPulses,
    TimeSpan RawDuration,
    TimeSpan Duration,
    double TimeBaseCorrectionPpm,
    IReadOnlyList<string> Warnings);

/// <summary>Frecuencias que mide el contador al terminar el conteo de la fila.</summary>
/// <param name="ReferenceHz">Frecuencia del patrón [Hz] (corregida con el factor ppm en el FPGA), o <c>null</c> sin señal.</param>
/// <param name="UnderTestHz">Frecuencia del IBP [Hz] (corregida con el factor ppm en el FPGA), o <c>null</c> sin señal.</param>
public sealed record CounterFrequencies(double? ReferenceHz, double? UnderTestHz);

/// <summary>
/// Un contador de pulsos visto por el asistente de calibración, con la secuencia de una fila partida en fases para poder
/// arrancar dos equipos casi a la vez: primero se prepara cada uno (lo lento: configuración, registros a cero, alarmas) y
/// después se abre la compuerta con <b>un solo comando</b>. Implementaciones: <c>Fca3100PulseCounter</c> (sobre
/// <see cref="IFca3100Client"/> + <see cref="IFca3100GateControl"/>) y <c>FpgaPulseCounter</c> (sobre
/// <see cref="Fpga.IFpgaCounterClient"/>), ambas en Application. Se registran en DI como <c>IEnumerable&lt;IPulseCounter&gt;</c>.
/// Ninguna operación se ejecuta a la vez que otra del mismo contador (lo garantiza el cliente de cada equipo).
/// </summary>
public interface IPulseCounter
{
    /// <summary>Qué contador es.</summary>
    CounterKind Kind { get; }

    /// <summary>Nombre para el usuario: «FCA3100» o «Contador FPGA».</summary>
    string DisplayName { get; }

    /// <summary><c>true</c> si se usa el simulador (la UI lo rotula «MODO SIMULACIÓN»).</summary>
    bool IsSimulated { get; }

    /// <summary>Identidad del equipo conectado, o <c>null</c>.</summary>
    InstrumentIdentity? Identity { get; }

    /// <summary>
    /// <c>true</c> si puede medir una fila ahora: FCA3100 armado; FPGA conectado, en modo AUTO y sin alarmas graves.
    /// </summary>
    bool IsReady { get; }

    /// <summary>Por qué no está listo, en español y con la acción a seguir, o <c>null</c> si está listo.</summary>
    string? NotReadyReason { get; }

    /// <summary>Cambió <see cref="IsReady"/> o <see cref="NotReadyReason"/> (puede llegar desde un hilo de fondo).</summary>
    event EventHandler? StateChanged;

    /// <summary>
    /// Deja el contador listo para abrir la compuerta con un solo comando: FCA3100 en totalizado A+B con los registros a
    /// cero; FPGA con <c>CLR</c>, <c>ALM:CLR</c> y modo AUTO comprobado.
    /// </summary>
    /// <param name="gate">Tiempo de medición T (el FPGA lo necesita en ms enteros).</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="InstrumentException">Si no está listo o falla la comunicación.</exception>
    Task PrepareGateAsync(TimeSpan gate, CancellationToken cancellationToken);

    /// <summary>Abre la compuerta con un único comando y devuelve el instante (reloj del PC). Requiere <see cref="PrepareGateAsync"/>.</summary>
    /// <param name="cancellationToken">Cancelación (antes de enviar el comando).</param>
    /// <returns>Instante de apertura.</returns>
    /// <exception cref="InstrumentException">Si falla la comunicación o el equipo rechaza el comando.</exception>
    Task<CounterGateStart> StartGateAsync(CancellationToken cancellationToken);

    /// <summary>Pulsos acumulados sin detener el conteo (FCA3100: <c>FETC:ARR? -1</c>; FPGA: <c>COUNT?</c>).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Lectura en vivo.</returns>
    /// <exception cref="InstrumentException">Si falla la comunicación.</exception>
    Task<CounterLiveCounts> ReadLiveCountsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Termina la compuerta y devuelve el conteo final. FCA3100: espera a que pasen T desde <paramref name="start"/> (reloj del
    /// PC) y envía <c>TOT:GATE OFF</c>. FPGA: espera el mensaje <c>!FIN</c> (el equipo cierra solo y exactamente en T), con un
    /// tiempo máximo de T + margen.
    /// </summary>
    /// <param name="start">Instante devuelto por <see cref="StartGateAsync"/>.</param>
    /// <param name="gate">Tiempo de medición T.</param>
    /// <param name="cancellationToken">Cancelación («Parar»): quien llama debe después invocar <see cref="AbortGateAsync"/>.</param>
    /// <returns>Conteo final y tiempo real de compuerta.</returns>
    /// <exception cref="InstrumentException">Si falla la comunicación, hay una alarma que invalida la fila o no llega el fin.</exception>
    Task<CounterGateResult> CompleteGateAsync(CounterGateStart start, TimeSpan gate, CancellationToken cancellationToken);

    /// <summary>Frecuencia del patrón y del IBP al terminar el conteo (FCA3100: modo frecuencia A y B; FPGA: <c>FREQ? 1</c> y <c>FREQ? 2</c>).</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <returns>Frecuencias.</returns>
    /// <exception cref="InstrumentException">Si falla la comunicación.</exception>
    Task<CounterFrequencies> MeasureFrequenciesAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Cierra o cancela la compuerta si estaba abierta (FCA3100: <c>TOT:GATE OFF</c>; FPGA: <c>CLR</c>). Hace lo posible y
    /// <b>nunca lanza</b>: se usa al parar o tras un fallo.
    /// </summary>
    Task AbortGateAsync();
}

/// <summary>
/// Apertura de la compuerta del FCA3100 partida en dos fases (lo implementará <c>Fca3100Client</c> junto a
/// <see cref="IFca3100Client"/>, sin cambiar ese contrato). <see cref="IFca3100Client.OpenGateAsync"/> equivale a
/// <see cref="PrepareGateAsync"/> seguido de <see cref="StartPreparedGateAsync"/>.
/// </summary>
public interface IFca3100GateControl
{
    /// <summary>Vuelve a aplicar la configuración armada y deja el totalizado A+B con los registros a cero y la compuerta cerrada.</summary>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="InstrumentException">Si no está armado o falla la comunicación.</exception>
    Task PrepareGateAsync(CancellationToken cancellationToken = default);

    /// <summary>Envía solo <c>TOT:GATE ON</c> (sin más comandos antes) y devuelve el timestamp del PC tomado justo después de enviarlo.</summary>
    /// <param name="cancellationToken">Cancelación (antes de enviar).</param>
    /// <returns>Timestamp (<see cref="TimeProvider.GetTimestamp"/>).</returns>
    /// <exception cref="InstrumentException">Si no se preparó o falla la comunicación.</exception>
    Task<long> StartPreparedGateAsync(CancellationToken cancellationToken = default);
}
