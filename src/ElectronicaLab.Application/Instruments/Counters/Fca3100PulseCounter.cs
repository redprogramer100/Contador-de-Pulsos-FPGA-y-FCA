namespace ElectronicaLab.Application.Instruments.Counters;

/// <summary>
/// El FCA3100 visto como <see cref="IPulseCounter"/> (ADR 0012). Hace la misma secuencia SCPI que
/// la versión anterior de un solo contador, partida en fases: preparar = volver a armar en totalizado A+B con los registros
/// a cero; abrir = solo <c>TOT:GATE ON</c>; terminar = esperar T desde la apertura (reloj del PC) y <c>TOT:GATE OFF</c> con
/// la lectura final; frecuencias = A y después B. El tiempo de compuerta lo mide el PC (sin corrección ppm).
/// </summary>
public sealed class Fca3100PulseCounter : IPulseCounter
{
    private readonly IFca3100Client _client;
    private readonly IFca3100GateControl _gate;
    private readonly TimeProvider _timeProvider;
    private long _startTimestamp;

    /// <summary>Crea el adaptador.</summary>
    /// <param name="client">Cliente del FCA3100.</param>
    /// <param name="gate">Apertura en dos fases (el mismo objeto que <paramref name="client"/>).</param>
    /// <param name="timeProvider">Reloj (espera de T e instante de apertura).</param>
    public Fca3100PulseCounter(IFca3100Client client, IFca3100GateControl gate, TimeProvider timeProvider)
    {
        _client = client;
        _gate = gate;
        _timeProvider = timeProvider;
        _client.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public event EventHandler? StateChanged;

    /// <inheritdoc />
    public CounterKind Kind => CounterKind.Fca3100;

    /// <inheritdoc />
    public string DisplayName => "FCA3100";

    /// <inheritdoc />
    public bool IsSimulated => _client.IsSimulated;

    /// <inheritdoc />
    public InstrumentIdentity? Identity => _client.Identity;

    /// <inheritdoc />
    public bool IsReady => _client.State == InstrumentConnectionState.Armed;

    /// <inheritdoc />
    public string? NotReadyReason => _client.State switch
    {
        InstrumentConnectionState.Armed => null,
        InstrumentConnectionState.Connected => "El FCA3100 está conectado pero sin configurar: abre «Conexión FCA3100» y pulsa Aplicar y armar.",
        InstrumentConnectionState.Connecting => "El FCA3100 se está conectando…",
        InstrumentConnectionState.Error => (_client.LastError ?? "Falla del FCA3100.") + " Abre «Conexión FCA3100» y vuelve a conectar.",
        _ => "El FCA3100 no está conectado: abre «Conexión FCA3100», conéctalo y ármalo.",
    };

    /// <inheritdoc />
    public Task PrepareGateAsync(TimeSpan gate, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(gate, TimeSpan.Zero);
        return _gate.PrepareGateAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CounterGateStart> StartGateAsync(CancellationToken cancellationToken)
    {
        long requested = _timeProvider.GetTimestamp();
        long opened = await _gate.StartPreparedGateAsync(cancellationToken).ConfigureAwait(false);
        _startTimestamp = opened;
        DateTimeOffset startedAt = _timeProvider.GetLocalNow() - _timeProvider.GetElapsedTime(opened);

        // VISA no confirma la escritura: la latencia es la cota «pedido → entregado al driver».
        return new CounterGateStart(CounterKind.Fca3100, opened, startedAt, _timeProvider.GetElapsedTime(requested, opened));
    }

    /// <inheritdoc />
    public async Task<CounterLiveCounts> ReadLiveCountsAsync(CancellationToken cancellationToken)
    {
        Fca3100Counts counts = await _client.ReadCountsAsync(cancellationToken).ConfigureAwait(false);
        return new CounterLiveCounts(counts.PulsesA, counts.PulsesB, _timeProvider.GetElapsedTime(_startTimestamp));
    }

    /// <inheritdoc />
    public async Task<CounterGateResult> CompleteGateAsync(CounterGateStart start, TimeSpan gate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        TimeSpan remaining = gate - _timeProvider.GetElapsedTime(start.Timestamp);
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        // Una vez decidido el cierre no se cancela a medias: la compuerta no puede quedar abierta.
        Fca3100GateResult result = await _client.CloseGateAsync(CancellationToken.None).ConfigureAwait(false);
        return new CounterGateResult(result.PulsesA, result.PulsesB, result.Duration, result.Duration, 0, []);
    }

    /// <inheritdoc />
    public async Task<CounterFrequencies> MeasureFrequenciesAsync(CancellationToken cancellationToken)
    {
        // Primero A (patrón) y luego B (IBP), como siempre.
        double? referenceHz = await _client.MeasureFrequencyAsync(CounterInput.A, cancellationToken).ConfigureAwait(false);
        double? underTestHz = await _client.MeasureFrequencyAsync(CounterInput.B, cancellationToken).ConfigureAwait(false);
        return new CounterFrequencies(referenceHz, underTestHz);
    }

    /// <inheritdoc />
    public async Task AbortGateAsync()
    {
        try
        {
            await _client.CloseGateAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InstrumentException or ObjectDisposedException or InvalidOperationException)
        {
            // Compuerta ya cerrada o sesión caída: el cliente ya registró el fallo; aquí no se oculta la causa original.
        }
    }
}
