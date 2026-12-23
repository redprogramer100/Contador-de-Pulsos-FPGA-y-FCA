using System.Globalization;
using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Infrastructure.Instruments.Visa;

namespace ElectronicaLab.Infrastructure.Instruments.Fca3100;

/// <summary>
/// Simulador del FCA3100 a nivel SCPI: responde a <c>*IDN?</c>, <c>SYST:ERR?</c>, totalizado A+B con compuerta,
/// <c>READ?</c> de frecuencia y valida el nivel de disparo según la atenuación. Permite inyectar fallos
/// (desconexión, sin señal, error del equipo). Se usa en pruebas y, si se configura, en la app (con rótulo "simulado").
/// </summary>
public sealed class SimulatedFca3100Transport : IScpiTransport
{
    /// <summary>Recurso del simulador.</summary>
    public const string SimulatedResource = "USB0::0x0699::0x3001::SIM00001::INSTR";

    /// <summary>Respuesta de <c>*IDN?</c> del simulador.</summary>
    public const string IdentityResponse = "Tektronix,FCA3100,SIM00001,V1.30 (simulado)";

    private readonly TimeProvider _timeProvider;
    private readonly Queue<string> _output = new();
    private readonly Queue<string> _errors = new();
    private readonly Dictionary<int, int> _attenuation = new() { [1] = 1, [2] = 1 };
    private bool _totalize;
    private int _frequencyChannel = 1;
    private bool _gateOpen;
    private DateTimeOffset _gateOpenedAt;
    private double _accumulatedSeconds;

    /// <summary>Crea el simulador.</summary>
    /// <param name="resourceName">Recurso.</param>
    /// <param name="timeProvider">Reloj (para la compuerta).</param>
    public SimulatedFca3100Transport(string resourceName, TimeProvider timeProvider)
    {
        ResourceName = resourceName;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public string ResourceName { get; }

    /// <inheritdoc />
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Frecuencia simulada en A [Hz].</summary>
    public double FrequencyAHz { get; set; } = 250;

    /// <summary>Frecuencia simulada en B [Hz].</summary>
    public double FrequencyBHz { get; set; } = 252;

    /// <summary>Simula cable desconectado: toda operación falla.</summary>
    public bool IsUnplugged { get; set; }

    /// <summary>Simula ausencia de señal: <c>READ?</c> agota el tiempo de espera.</summary>
    public bool NoSignal { get; set; }

    /// <summary>Si un comando empieza por este texto, el equipo lo rechaza con <c>-222,"Data out of range"</c>.</summary>
    public string? RejectCommandStartingWith { get; set; }

    /// <summary>Comandos recibidos (para las pruebas).</summary>
    public List<string> Received { get; } = [];

    /// <summary><c>true</c> después de <see cref="Dispose"/>.</summary>
    public bool IsDisposed { get; private set; }

    /// <summary><c>true</c> si la compuerta de totalizado está abierta.</summary>
    public bool IsGateOpen => _gateOpen;

    /// <inheritdoc />
    public void Write(string command)
    {
        EnsureUsable();
        Received.Add(command);
        if (RejectCommandStartingWith is { Length: > 0 } rejected && command.StartsWith(rejected, StringComparison.OrdinalIgnoreCase))
        {
            _errors.Enqueue("-222,\"Data out of range\"");
            return;
        }

        string upper = command.Trim().ToUpperInvariant();
        string[] parts = upper.Split(' ', 2, StringSplitOptions.TrimEntries);
        string header = parts[0];
        string argument = parts.Length > 1 ? parts[1] : string.Empty;
        switch (header)
        {
            case "*IDN?":
                _output.Enqueue(IdentityResponse);
                break;
            case "SYST:ERR?":
                _output.Enqueue(_errors.Count > 0 ? _errors.Dequeue() : "0,\"No error\"");
                break;
            case "*RST":
                _totalize = false;
                _gateOpen = false;
                _accumulatedSeconds = 0;
                _attenuation[1] = 1;
                _attenuation[2] = 1;
                break;
            case "*CLS":
                _errors.Clear();
                break;
            case "CONF:TOT:CONT":
                _totalize = true;
                _gateOpen = false;
                _accumulatedSeconds = 0;
                break;
            case "CONF:FREQ":
                _totalize = false;
                _frequencyChannel = argument.Contains("@2", StringComparison.Ordinal) ? 2 : 1;
                break;
            case "INP:ATT" or "INP2:ATT":
                _attenuation[header.StartsWith("INP2", StringComparison.Ordinal) ? 2 : 1] = argument == "10" ? 10 : 1;
                break;
            case "INP:LEV" or "INP2:LEV":
                ValidateLevel(header.StartsWith("INP2", StringComparison.Ordinal) ? 2 : 1, argument);
                break;
            case "TOT:GATE":
                SetGate(argument is "ON" or "1");
                break;
            case "FETC:ARR?":
                _output.Enqueue(TotalizeResponse());
                break;
            case "READ?":
                if (!NoSignal)
                {
                    double hz = _frequencyChannel == 2 ? FrequencyBHz : FrequencyAHz;
                    _output.Enqueue(hz.ToString("+0.00000000000E+000", CultureInfo.InvariantCulture));
                }

                break;
            default:
                if (header.EndsWith('?'))
                {
                    _errors.Enqueue("-113,\"Undefined header\"");
                }

                break;
        }
    }

    /// <inheritdoc />
    public string Read()
    {
        EnsureUsable();
        if (_output.Count == 0)
        {
            throw new InstrumentException(InstrumentErrorKind.Timeout, "El equipo no respondió a tiempo al leer la respuesta.");
        }

        return _output.Dequeue();
    }

    /// <inheritdoc />
    public void Clear()
    {
        EnsureUsable();
        _output.Clear();
    }

    /// <inheritdoc />
    public void Dispose() => IsDisposed = true;

    private void EnsureUsable()
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (IsUnplugged)
        {
            throw new InstrumentException(InstrumentErrorKind.Communication, "Falla de comunicación VISA (simulada): cable desconectado.");
        }
    }

    private void ValidateLevel(int channel, string argument)
    {
        double limit = _attenuation[channel] == 10 ? 50 : 5;
        if (!double.TryParse(argument, NumberStyles.Float, CultureInfo.InvariantCulture, out double level) || Math.Abs(level) > limit)
        {
            _errors.Enqueue("-222,\"Data out of range\"");
        }
    }

    private void SetGate(bool open)
    {
        DateTimeOffset now = _timeProvider.GetUtcNow();
        if (open && !_gateOpen)
        {
            _gateOpenedAt = now;
        }
        else if (!open && _gateOpen)
        {
            _accumulatedSeconds += (now - _gateOpenedAt).TotalSeconds;
        }

        _gateOpen = open;
    }

    private string TotalizeResponse()
    {
        if (!_totalize)
        {
            return "9.91E+37";
        }

        double seconds = _accumulatedSeconds + (_gateOpen ? (_timeProvider.GetUtcNow() - _gateOpenedAt).TotalSeconds : 0);
        double a = Math.Floor(FrequencyAHz * seconds);
        double b = Math.Floor(FrequencyBHz * seconds);
        return string.Create(CultureInfo.InvariantCulture, $"{a:+0.00000000000E+000},{b:+0.00000000000E+000}");
    }
}

/// <summary>Fábrica del simulador: un único instrumento <see cref="SimulatedFca3100Transport.SimulatedResource"/>.</summary>
public sealed class SimulatedFca3100TransportFactory : IScpiTransportFactory
{
    private readonly TimeProvider _timeProvider;
    private readonly SimulatedFlowSignal? _signal;

    /// <summary>Crea la fábrica.</summary>
    /// <param name="timeProvider">Reloj.</param>
    public SimulatedFca3100TransportFactory(TimeProvider timeProvider)
        : this(timeProvider, null)
    {
    }

    /// <summary>Crea la fábrica con una señal compartida con el simulador del contador FPGA («Ambos» simulado).</summary>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="signal">Frecuencias del patrón (A) y del IBP (B), o <c>null</c> para 250 Hz y 252 Hz.</param>
    public SimulatedFca3100TransportFactory(TimeProvider timeProvider, SimulatedFlowSignal? signal)
    {
        _timeProvider = timeProvider;
        _signal = signal;
    }

    /// <inheritdoc />
    public bool IsSimulated => true;

    /// <summary>Último transporte abierto (para las pruebas).</summary>
    public SimulatedFca3100Transport? LastOpened { get; private set; }

    /// <summary>Si es <c>true</c>, <see cref="Open"/> falla como si no hubiera equipo.</summary>
    public bool FailOpen { get; set; }

    /// <summary>Cuántas veces se intentó abrir.</summary>
    public int OpenAttempts { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<string> FindResources(string expression) => [SimulatedFca3100Transport.SimulatedResource, "USB0::0x0957::0x1755::OTHER::INSTR"];

    /// <inheritdoc />
    public IScpiTransport Open(string resourceName, TimeSpan timeout)
    {
        OpenAttempts++;
        if (FailOpen || !string.Equals(resourceName, SimulatedFca3100Transport.SimulatedResource, StringComparison.OrdinalIgnoreCase))
        {
            throw new InstrumentException(InstrumentErrorKind.NotFound, $"No se encontró el instrumento «{resourceName}». Comprueba el cable USB y que el equipo esté encendido.");
        }

        LastOpened = new SimulatedFca3100Transport(resourceName, _timeProvider) { Timeout = timeout };
        if (_signal is not null)
        {
            LastOpened.FrequencyAHz = _signal.ReferenceHz;
            LastOpened.FrequencyBHz = _signal.UnderTestHz;
        }

        return LastOpened;
    }
}
