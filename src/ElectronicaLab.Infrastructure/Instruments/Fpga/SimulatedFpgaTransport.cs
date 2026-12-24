using System.Collections.Concurrent;
using System.Globalization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Fpga;
using ElectronicaLab.Infrastructure.Instruments.Serial;

namespace ElectronicaLab.Infrastructure.Instruments.Fpga;

/// <summary>
/// Simulador del contador FPGA IBMETRO a nivel de línea serie (firmware v1.3): responde a <c>*IDN?</c>, <c>*RST</c>,
/// <c>HELP?</c>, <c>STAT?</c>, <c>ALM?</c>, <c>ALM:CLR</c>, <c>START</c>, <c>STOP</c>, <c>CLR</c>, <c>GATE</c> (OK y
/// <c>!FIN</c> a los T ms con el <see cref="TimeProvider"/>), <c>GATE:DEL/WARN/MAN</c>, <c>COUNT?</c>, <c>FINAL?</c>,
/// <c>FREQ?</c> (4 líneas sin canal), <c>FREQ:GATE</c>, <c>CH:SRC/EDGE/FILT</c> y <c>CH?</c>.
/// <para>
/// Señales: la fuente 1 (BNC1 a 5 V) ve el patrón y la fuente 3 (BNC2 a 5 V) el IBP de <see cref="SimulatedFlowSignal"/>;
/// las demás fuentes no ven señal. Como en la placa v1.3, al encender y con <c>*RST</c> queda CH1 = 1, CH2 = 3, CH3 = 6,
/// CH4 = 10, flanco de subida y <b>filtro 0</b> (el <c>CH:FILT</c> no se guarda). La base de tiempo tiene un error de
/// <see cref="FrequencyErrorPpm"/> (−16 ppm por defecto): el FPGA ve las frecuencias multiplicadas por (1 + e·10⁻⁶).
/// </para>
/// <para>
/// Filtro de ruido: un canal cuya señal supera la frecuencia máxima de su filtro (1 / (2·n·10 ns)) no cuenta nada, y los
/// picos de ruido de <see cref="NoiseGlitchesPerSecond"/> (de <see cref="NoiseGlitchWidthNanoseconds"/> de ancho) solo se
/// cuentan en los canales cuyo filtro es más corto que el pico. Dos canales en la misma fuente con filtros distintos
/// cuentan lo mismo si no hay ruido (prueba «Probar filtro»). <c>FREQ?</c> mide solo la señal, sin los picos.
/// </para>
/// Fallos inyectables: sin respuesta, selector en MANUAL (<see cref="SetMode"/>), alarmas (<see cref="RaiseAlarm"/>),
/// puerto perdido, <c>!FIN</c> perdido y latencia de respuesta. Solo para pruebas y para <c>Fpga:Simulate = true</c>.
/// </summary>
public sealed class SimulatedFpgaTransport : ISerialLineTransport
{
    /// <summary>Respuesta de <c>*IDN?</c> del contador real (el simulador responde lo mismo).</summary>
    public const string DefaultIdentity = IFpgaCounterClient.ExpectedIdentity;

    private const string HelpResponse = "*IDN? *RST HELP? STAT? ALM? ALM:CLR START STOP CLR GATE GATE:DEL GATE:WARN GATE:MAN COUNT? FINAL? FREQ? FREQ:GATE CH:SRC CH:EDGE CH:FILT CH?";

    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private readonly SimulatedFlowSignal _signal;
    private readonly BlockingCollection<string> _output = new();
    private readonly List<string> _received = [];
    private readonly int[] _sources = new int[FpgaProtocol.ChannelCount];
    private readonly FpgaEdge[] _edges = new FpgaEdge[FpgaProtocol.ChannelCount];
    private readonly int[] _filters = new int[FpgaProtocol.ChannelCount];
    private readonly long[] _final = new long[FpgaProtocol.ChannelCount];
    private FpgaMeasurementState _state;
    private FpgaMode _mode = FpgaMode.Auto;
    private FpgaAlarms _alarms;
    private int[] _mask = [1, 2, 3, 4];
    private int _frequencyGateMs = 1000;
    private long _gateDelayMs;
    private long _gateMs;
    private long _startTimestamp;
    private decimal _finalSeconds;
    private int _generation;
    private ITimer? _gateTimer;
    private bool _busy;
    private bool _disposed;

    /// <summary>Crea el simulador con la configuración de encendido de la placa.</summary>
    /// <param name="portName">Puerto simulado.</param>
    /// <param name="timeProvider">Reloj (compuerta y <c>!FIN</c>).</param>
    /// <param name="signal">Señales del patrón y del IBP (compartidas con el simulador del FCA3100).</param>
    public SimulatedFpgaTransport(string portName, TimeProvider timeProvider, SimulatedFlowSignal? signal = null)
    {
        PortName = portName;
        _timeProvider = timeProvider;
        _signal = signal ?? new SimulatedFlowSignal();
        ResetConfiguration();
    }

    /// <inheritdoc />
    public string PortName { get; }

    /// <inheritdoc />
    public bool IsOpen => !_disposed && !IsPortLost;

    /// <summary>Error de la base de tiempo [ppm]: el FPGA mide f·(1 + e·10⁻⁶). La guía midió unos −16 ppm.</summary>
    public double FrequencyErrorPpm { get; set; } = -16;

    /// <summary>Picos de ruido por segundo en las fuentes 1 y 3 (0 = señal limpia, por defecto).</summary>
    public double NoiseGlitchesPerSecond { get; set; }

    /// <summary>Ancho de los picos de ruido [ns]: un filtro de al menos este ancho los quita (100 ns por defecto).</summary>
    public int NoiseGlitchWidthNanoseconds { get; set; } = 100;

    /// <summary>Latencia de cada respuesta (el equipo real tarda 50–70 ms). 0 = inmediata.</summary>
    public TimeSpan ResponseLatency { get; set; }

    /// <summary>Respuesta de <c>*IDN?</c> (para simular otro equipo en el puerto).</summary>
    public string IdentityResponse { get; set; } = DefaultIdentity;

    /// <summary>Si es <c>true</c>, el equipo no responde a ningún comando (los mensajes <c>!</c> sí salen).</summary>
    public bool SwallowResponses { get; set; }

    /// <summary>Simula el USB desenchufado: toda escritura o lectura falla.</summary>
    public bool IsPortLost { get; set; }

    /// <summary>Si es <c>true</c>, la próxima compuerta termina sin enviar <c>!FIN</c> (se recupera con <c>FINAL?</c>).</summary>
    public bool DropNextFin { get; set; }

    /// <summary><c>true</c> si llegó un comando antes de entregar la respuesta del anterior (la app debe enviar uno a la vez).</summary>
    public bool OverlapDetected { get; private set; }

    /// <summary>Estado de la medición.</summary>
    public FpgaMeasurementState MeasurementState
    {
        get
        {
            lock (_sync)
            {
                return CurrentState();
            }
        }
    }

    /// <summary>Comandos recibidos, en orden (copia).</summary>
    public IReadOnlyList<string> Received
    {
        get
        {
            lock (_sync)
            {
                return _received.ToList();
            }
        }
    }

    /// <summary>Fuente física configurada en un canal (1..4).</summary>
    /// <param name="channel">Canal.</param>
    /// <returns>Fuente.</returns>
    public int SourceOf(int channel)
    {
        lock (_sync)
        {
            return _sources[channel - 1];
        }
    }

    /// <summary>Filtro de ruido configurado en un canal (1..4) [ciclos de 10 ns].</summary>
    /// <param name="channel">Canal.</param>
    /// <returns>Ciclos.</returns>
    public int FilterOf(int channel)
    {
        lock (_sync)
        {
            return _filters[channel - 1];
        }
    }

    /// <summary>Simula que alguien mueve el selector AUTO/MAN: envía <c>!MODO</c>. La compuerta en curso sigue contando.</summary>
    /// <param name="mode">Nuevo modo.</param>
    public void SetMode(FpgaMode mode)
    {
        lock (_sync)
        {
            if (_mode == mode)
            {
                return;
            }

            _mode = mode;
        }

        Spontaneous(mode == FpgaMode.Manual ? "!MODO MAN" : "!MODO AUTO");
    }

    /// <summary>Activa bits de alarma (se mantienen hasta <c>ALM:CLR</c>) y envía <c>!ALM</c> si alguno es nuevo.</summary>
    /// <param name="alarms">Bits.</param>
    public void RaiseAlarm(FpgaAlarms alarms)
    {
        string? message = null;
        lock (_sync)
        {
            FpgaAlarms fresh = alarms & ~_alarms;
            _alarms |= alarms;
            if (fresh != FpgaAlarms.None)
            {
                message = "!ALM " + AlarmBits(_alarms);
            }
        }

        if (message is not null)
        {
            Spontaneous(message);
        }
    }

    /// <summary>Simula un apagado y encendido de la placa (vuelve la configuración de encendido v1.3: CH1 = 1, CH2 = 3, filtro 0).</summary>
    public void PowerCycle()
    {
        lock (_sync)
        {
            _generation++;
            _gateTimer?.Dispose();
            _gateTimer = null;
            _state = FpgaMeasurementState.Idle;
            _alarms = FpgaAlarms.None;
            ResetConfiguration();
        }
    }

    /// <inheritdoc />
    public void WriteLine(string line)
    {
        EnsureUsable();
        ArgumentNullException.ThrowIfNull(line);
        string command = line.Trim();
        List<string> responses;
        lock (_sync)
        {
            _received.Add(command);
            if (_busy)
            {
                OverlapDetected = true;
            }

            responses = Execute(command);
        }

        if (SwallowResponses || responses.Count == 0)
        {
            return;
        }

        TimeSpan latency = ResponseLatency;
        if (latency <= TimeSpan.Zero)
        {
            Deliver(responses);
            return;
        }

        lock (_sync)
        {
            _busy = true;
        }

        // Latencia en tiempo real (no del reloj de la prueba): es la del cable y el intérprete, no de la medición.
        _ = Task.Delay(latency).ContinueWith(
            _ =>
            {
                lock (_sync)
                {
                    _busy = false;
                }

                Deliver(responses);
            },
            TaskScheduler.Default);
    }

    /// <inheritdoc />
    public string? ReadLine(TimeSpan timeout)
    {
        EnsureUsable();
        try
        {
            return _output.TryTake(out string? line, timeout) ? line : null;
        }
        catch (ObjectDisposedException ex)
        {
            throw new InstrumentException(InstrumentErrorKind.Communication, "Puerto simulado cerrado.", ex);
        }
    }

    /// <inheritdoc />
    public void Close() => Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            _gateTimer?.Dispose();
            _gateTimer = null;
        }

        _output.CompleteAdding();
    }

    private static string AlarmBits(FpgaAlarms alarms) => Convert.ToString((int)alarms, 2).PadLeft(8, '0');

    private static string Seconds(decimal seconds) => seconds.ToString("0.000000000", CultureInfo.InvariantCulture);

    private void ResetConfiguration()
    {
        // Valores de encendido y de *RST del firmware v1.3: CH1=1 (BNC1 5 V), CH2=3 (BNC2 5 V), CH3=6, CH4=10, flanco de
        // subida, filtro 0 (no se guarda) y ventana 1 s. Hasta la v1.2 eran CH1=0 y CH2=2 (rutas de 3,3 V).
        int[] defaults = [FpgaBoardDescriptions.FirmwareDefaultChannel1Source, FpgaBoardDescriptions.FirmwareDefaultChannel2Source, 6, 10];
        for (int i = 0; i < FpgaProtocol.ChannelCount; i++)
        {
            _sources[i] = defaults[i];
            _edges[i] = FpgaEdge.Rising;
            _filters[i] = 0;
            _final[i] = 0;
        }

        _mask = [1, 2, 3, 4];
        _frequencyGateMs = 1000;
        _gateDelayMs = 0;
        _gateMs = 0;
        _finalSeconds = 0;
    }

    private void EnsureUsable()
    {
        if (_disposed)
        {
            throw new InstrumentException(InstrumentErrorKind.Communication, "Puerto simulado cerrado.");
        }

        if (IsPortLost)
        {
            throw new InstrumentException(InstrumentErrorKind.Communication, $"Se perdió la comunicación con el puerto {PortName} (simulado: USB desconectado).");
        }
    }

    private void Deliver(IEnumerable<string> lines)
    {
        foreach (string line in lines)
        {
            try
            {
                _output.Add(line);
            }
            catch (InvalidOperationException)
            {
                return; // Puerto cerrado mientras tanto.
            }
        }
    }

    private void Spontaneous(string line) => Deliver([line]);

    private List<string> Execute(string command)
    {
        if (command.Length > FpgaProtocol.MaxCommandLength)
        {
            return ["ERR 5"];
        }

        string[] parts = command.ToUpperInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return [];
        }

        string header = parts[0];
        string[] args = parts[1..];
        bool manualBlocked = header is "START" or "GATE" or "STOP" or "CLR";
        if (manualBlocked && _mode == FpgaMode.Manual)
        {
            return ["ERR 3"];
        }

        switch (header)
        {
            case "*IDN?":
                return [IdentityResponse];
            case "*RST":
                _generation++;
                _gateTimer?.Dispose();
                _state = FpgaMeasurementState.Idle;
                ResetConfiguration();
                return [FpgaProtocol.Ok];
            case "HELP?":
                return [HelpResponse];
            case "STAT?":
                return [StatusLine()];
            case "ALM?":
                return ["ALM " + AlarmBits(_alarms)];
            case "ALM:CLR":
                _alarms = FpgaAlarms.None;
                return [FpgaProtocol.Ok];
            case "CLR":
                _generation++;
                _gateTimer?.Dispose();
                _gateTimer = null;
                _state = FpgaMeasurementState.Idle;
                _gateMs = 0;
                _finalSeconds = 0;
                Array.Clear(_final);
                return [FpgaProtocol.Ok];
            case "START":
                return StartMeasurement(0, args);
            case "GATE":
                return args.Length >= 1 && long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out long gateMs)
                    && gateMs is >= FpgaProtocol.MinGateMilliseconds and <= FpgaProtocol.MaxGateMilliseconds
                    ? StartMeasurement(gateMs, args[1..])
                    : Reject();
            case "STOP":
                if (CurrentState() is FpgaMeasurementState.Counting or FpgaMeasurementState.Armed)
                {
                    string? fin = Finish(ElapsedCountingSeconds());
                    return fin is null ? [FpgaProtocol.Ok] : [FpgaProtocol.Ok, fin];
                }

                return [FpgaProtocol.Ok];
            case "GATE:DEL" or "GATE:WARN" or "GATE:MAN":
                if (args.Length != 1 || !long.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                {
                    return Reject();
                }

                if (header == "GATE:DEL")
                {
                    _gateDelayMs = value;
                }

                return [FpgaProtocol.Ok];
            case "COUNT?":
                return [CountLine("CNT", ElapsedCountingSeconds(), live: true, args)];
            case "FINAL?":
                return [CountLine("FIN", _finalSeconds, live: false, args)];
            case "FREQ?":
                if (args.Length == 0)
                {
                    return Enumerable.Range(1, FpgaProtocol.ChannelCount).Select(FrequencyLine).ToList();
                }

                return TryChannel(args[0], out int frequencyChannel) ? [FrequencyLine(frequencyChannel)] : Reject();
            case "FREQ:GATE":
                if (args.Length == 1 && int.TryParse(args[0], NumberStyles.None, CultureInfo.InvariantCulture, out int window)
                    && window is >= FpgaProtocol.MinFrequencyGateMilliseconds and <= FpgaProtocol.MaxFrequencyGateMilliseconds)
                {
                    _frequencyGateMs = window;
                    return [FpgaProtocol.Ok];
                }

                return Reject();
            case "CH:SRC":
                if (args.Length == 2 && TryChannel(args[0], out int srcChannel)
                    && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int source) && source <= FpgaProtocol.MaxSource)
                {
                    _sources[srcChannel - 1] = source;
                    return [FpgaProtocol.Ok];
                }

                return Reject();
            case "CH:EDGE":
                if (args.Length == 2 && TryChannel(args[0], out int edgeChannel) && args[1].Length == 1 && "RFBO".Contains(args[1][0], StringComparison.Ordinal))
                {
                    _edges[edgeChannel - 1] = args[1][0] switch
                    {
                        'R' => FpgaEdge.Rising,
                        'F' => FpgaEdge.Falling,
                        'B' => FpgaEdge.Both,
                        _ => FpgaEdge.Off,
                    };
                    return [FpgaProtocol.Ok];
                }

                return Reject();
            case "CH:FILT":
                if (args.Length == 2 && TryChannel(args[0], out int filterChannel)
                    && int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int filter) && filter <= FpgaProtocol.MaxFilterCycles)
                {
                    _filters[filterChannel - 1] = filter;
                    return [FpgaProtocol.Ok];
                }

                return Reject();
            case "CH?":
                return args.Length == 1 && TryChannel(args[0], out int queried)
                    ? [string.Create(CultureInfo.InvariantCulture, $"CH{queried} SRC={_sources[queried - 1]} EDGE={FpgaProtocol.EdgeLetter(_edges[queried - 1])} FILT={_filters[queried - 1]}")]
                    : Reject();
            default:
                List<string> unknown = ["ERR 1"];
                AddAlarmLocked(FpgaAlarms.InvalidCommand, unknown);
                return unknown;
        }
    }

    private List<string> Reject()
    {
        List<string> result = ["ERR 2"];
        AddAlarmLocked(FpgaAlarms.InvalidCommand, result);
        return result;
    }

    private void AddAlarmLocked(FpgaAlarms alarm, List<string> output)
    {
        if ((_alarms & alarm) == 0)
        {
            _alarms |= alarm;
            output.Add("!ALM " + AlarmBits(_alarms));
        }
    }

    private static bool TryChannel(string text, out int channel) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out channel) && channel is >= 1 and <= FpgaProtocol.ChannelCount;

    private List<string> StartMeasurement(long gateMs, string[] args)
    {
        if (CurrentState() is FpgaMeasurementState.Counting or FpgaMeasurementState.Armed)
        {
            return ["ERR 4"];
        }

        if (args.Length > 0)
        {
            var channels = new List<int>();
            foreach (string item in args[0].Split(','))
            {
                if (!TryChannel(item, out int channel) || channels.Contains(channel))
                {
                    return Reject();
                }

                channels.Add(channel);
            }

            _mask = [.. channels.Order()];
        }

        _generation++;
        int generation = _generation;
        _gateMs = gateMs;
        _state = FpgaMeasurementState.Counting;
        Array.Clear(_final);
        _finalSeconds = 0;

        // El instante de apertura se fija ANTES de crear el temporizador (el reloj de pruebas puede adelantarse al crearlo).
        _startTimestamp = _timeProvider.GetTimestamp();
        _gateTimer?.Dispose();
        _gateTimer = null;
        if (gateMs > 0)
        {
            _gateTimer = _timeProvider.CreateTimer(
                _ => OnGateElapsed(generation),
                null,
                TimeSpan.FromMilliseconds(gateMs + _gateDelayMs),
                Timeout.InfiniteTimeSpan);
        }

        return [FpgaProtocol.Ok];
    }

    private void OnGateElapsed(int generation)
    {
        string? fin;
        lock (_sync)
        {
            if (generation != _generation || _disposed || _state != FpgaMeasurementState.Counting)
            {
                return;
            }

            fin = Finish(_gateMs / 1000m);
        }

        if (fin is not null)
        {
            Spontaneous(fin);
        }
    }

    // Cierra la medición: copia los conteos exactos del ciclo de cierre. Devuelve el !FIN (o null si se pierde a propósito).
    private string? Finish(decimal seconds)
    {
        _state = FpgaMeasurementState.Finished;
        _finalSeconds = seconds;
        for (int channel = 1; channel <= FpgaProtocol.ChannelCount; channel++)
        {
            _final[channel - 1] = _mask.Contains(channel) ? PulsesIn(channel, seconds) : 0;
        }

        _gateTimer?.Dispose();
        _gateTimer = null;
        string fin = CountLine("!FIN", seconds, live: false, []);
        if (DropNextFin)
        {
            DropNextFin = false;
            return null;
        }

        return fin;
    }

    private FpgaMeasurementState CurrentState()
    {
        if (_state == FpgaMeasurementState.Counting && _timeProvider.GetElapsedTime(_startTimestamp).TotalMilliseconds < _gateDelayMs)
        {
            return FpgaMeasurementState.Armed;
        }

        return _state;
    }

    private decimal ElapsedCountingSeconds()
    {
        if (_state != FpgaMeasurementState.Counting)
        {
            return _state == FpgaMeasurementState.Finished ? _finalSeconds : 0;
        }

        double ms = Math.Max(0, _timeProvider.GetElapsedTime(_startTimestamp).TotalMilliseconds - _gateDelayMs);
        if (_gateMs > 0)
        {
            ms = Math.Min(ms, _gateMs);
        }

        // El FPGA da el tiempo en ciclos de 10 ns: 9 decimales con los dos últimos en 0.
        return Math.Round((decimal)ms / 1000m, 8);
    }

    private double SignalHz(int channel)
    {
        double hz = _sources[channel - 1] switch
        {
            1 => _signal.ReferenceHz,
            3 => _signal.UnderTestHz,
            _ => 0,
        };

        // Por encima de la frecuencia máxima del filtro, los pulsos son más cortos que el filtro y no pasa ninguno.
        if (hz > FpgaNoiseFilter.MaxFrequencyHz(_filters[channel - 1]))
        {
            hz = 0;
        }

        double edges = _edges[channel - 1] switch
        {
            FpgaEdge.Rising or FpgaEdge.Falling => 1,
            FpgaEdge.Both => 2,
            _ => 0,
        };
        return hz * edges * (1 + (FrequencyErrorPpm * 1e-6));
    }

    private long PulsesIn(int channel, decimal seconds) => (long)Math.Floor((SignalHz(channel) + GlitchHz(channel)) * (double)seconds);

    // Picos de ruido que cruzan el umbral: solo en las fuentes con señal y solo si el filtro es más corto que el pico.
    private double GlitchHz(int channel) =>
        _sources[channel - 1] is 1 or 3 && _edges[channel - 1] != FpgaEdge.Off
            && FpgaNoiseFilter.ToNanoseconds(_filters[channel - 1]) < NoiseGlitchWidthNanoseconds
            ? NoiseGlitchesPerSecond
            : 0;

    private string CountLine(string prefix, decimal seconds, bool live, string[] args)
    {
        IEnumerable<int> channels = args.Length == 1 && TryChannel(args[0], out int only) ? [only] : Enumerable.Range(1, FpgaProtocol.ChannelCount);
        IEnumerable<string> values = channels.Select(channel =>
        {
            long count = live
                ? (_state == FpgaMeasurementState.Counting && _mask.Contains(channel) ? PulsesIn(channel, seconds) : _final[channel - 1])
                : _final[channel - 1];
            return string.Create(CultureInfo.InvariantCulture, $"C{channel}={count}");
        });
        return $"{prefix} T={Seconds(seconds)} {string.Join(' ', values)}";
    }

    private string FrequencyLine(int channel)
    {
        double hz = SignalHz(channel);
        double window = _frequencyGateMs / 1000d;
        long edges = (long)Math.Floor(hz * window);
        if (edges < 2)
        {
            return string.Create(CultureInfo.InvariantCulture, $"FRQ{channel}=NAN");
        }

        long n = edges - 1;
        long m = (long)Math.Round(n / hz * 1e8);
        double measured = n * 1e8 / m;
        return string.Create(CultureInfo.InvariantCulture, $"FRQ{channel}={measured:0.000} N={n} M={m}");
    }

    private string StatusLine()
    {
        FpgaMeasurementState state = CurrentState();
        string est = state switch
        {
            FpgaMeasurementState.Armed => "ARM",
            FpgaMeasurementState.Counting => "CONT",
            FpgaMeasurementState.Finished => "FIN",
            _ => "IDLE",
        };
        long remaining = 0;
        if ((state is FpgaMeasurementState.Counting or FpgaMeasurementState.Armed) && _gateMs > 0)
        {
            remaining = Math.Max(0, _gateMs + _gateDelayMs - (long)_timeProvider.GetElapsedTime(_startTimestamp).TotalMilliseconds);
        }

        string mode = _mode == FpgaMode.Manual ? "MAN" : "AUTO";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"STAT EST={est} MODO={mode} CH={string.Join(',', _mask)} T={Seconds(ElapsedCountingSeconds())} REST={remaining} ALM={AlarmBits(_alarms)}");
    }
}

/// <summary>
/// Fábrica del simulador del contador FPGA. Ofrece <see cref="SimulatedPortName"/> (marcado como FT232RL) y un COM3
/// cualquiera; incluye COM11 en la lista «del sistema» para demostrar que se filtra. Rechaza COM11 al abrir sin crear nada.
/// </summary>
public sealed class SimulatedFpgaTransportFactory : ISerialLineTransportFactory
{
    /// <summary>Puerto del contador simulado.</summary>
    public const string SimulatedPortName = "COM5";

    private readonly TimeProvider _timeProvider;
    private readonly SimulatedFlowSignal _signal;

    /// <summary>Crea la fábrica.</summary>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="signal">Señales simuladas (compartidas con el simulador del FCA3100 si se usa «Ambos»).</param>
    public SimulatedFpgaTransportFactory(TimeProvider timeProvider, SimulatedFlowSignal? signal = null)
    {
        _timeProvider = timeProvider;
        _signal = signal ?? new SimulatedFlowSignal();
    }

    /// <inheritdoc />
    public bool IsSimulated => true;

    /// <summary>Señales simuladas.</summary>
    public SimulatedFlowSignal Signal => _signal;

    /// <summary>Error de base de tiempo de los transportes que se abran [ppm].</summary>
    public double FrequencyErrorPpm { get; set; } = -16;

    /// <summary>Latencia de respuesta de los transportes que se abran.</summary>
    public TimeSpan ResponseLatency { get; set; }

    /// <summary>Último transporte abierto (para las pruebas).</summary>
    public SimulatedFpgaTransport? LastOpened { get; private set; }

    /// <summary>Intentos de apertura (los rechazados por puerto prohibido no cuentan: no se llega a abrir nada).</summary>
    public int OpenAttempts { get; private set; }

    /// <summary>Intentos rechazados por ser un puerto prohibido.</summary>
    public int ForbiddenRejections { get; private set; }

    /// <summary>Cuántas aperturas fallarán con un error de comunicación antes de la primera que funcione.</summary>
    public int CommunicationFailuresBeforeSuccess { get; set; }

    /// <summary>Acción opcional sobre cada transporte recién abierto (para inyectar fallos desde las pruebas).</summary>
    public Action<SimulatedFpgaTransport>? OnOpened { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<SerialPortCandidate> FindPorts() => SerialPortDiscovery.Build(
        ["COM11", "COM3", SimulatedPortName],
        new Dictionary<string, string?> { [SimulatedPortName] = "Contador FPGA simulado (FT232R)" });

    /// <inheritdoc />
    public ISerialLineTransport Open(string portName)
    {
        if (ForbiddenSerialPorts.IsForbidden(portName))
        {
            ForbiddenRejections++;
            throw new InstrumentException(InstrumentErrorKind.InvalidState, ForbiddenSerialPorts.Message);
        }

        OpenAttempts++;
        if (CommunicationFailuresBeforeSuccess > 0)
        {
            CommunicationFailuresBeforeSuccess--;
            throw new InstrumentException(InstrumentErrorKind.Communication, $"No se pudo abrir {portName} (simulado).");
        }

        if (!string.Equals(portName.Trim(), SimulatedPortName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InstrumentException(InstrumentErrorKind.NotFound, $"No se pudo abrir el puerto {portName}. Comprueba el cable USB del contador FPGA.");
        }

        var transport = new SimulatedFpgaTransport(SimulatedPortName, _timeProvider, _signal)
        {
            FrequencyErrorPpm = FrequencyErrorPpm,
            ResponseLatency = ResponseLatency,
        };
        OnOpened?.Invoke(transport);
        LastOpened = transport;
        return transport;
    }
}
