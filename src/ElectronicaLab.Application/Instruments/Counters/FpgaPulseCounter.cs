using System.Globalization;
using ElectronicaLab.Application.Instruments.Fpga;

namespace ElectronicaLab.Application.Instruments.Counters;

/// <summary>
/// El contador FPGA visto como <see cref="IPulseCounter"/> (ADR 0012, plan §6.2):
/// <list type="bullet">
/// <item>preparar: <c>STAT?</c> (en MAN no se mide), comprobar con <c>CH?</c> que la placa conserva la configuración,
/// <c>CLR</c> y <c>ALM:CLR</c> y, si la placa no coincide (si se apagó, la v1.3 vuelve a CH1 = 1, CH2 = 3 con el filtro a 0),
/// reaplicar la fuente, el flanco y el filtro;</item>
/// <item>abrir: un solo <c>GATE &lt;T ms&gt; 1,2</c>; terminar: esperar el <c>!FIN</c> (el equipo cierra solo en T exactos)
/// con un máximo de T + margen;</item>
/// <item>alarmas de desborde o PLL invalidan la lectura; las demás quedan como avisos;</item>
/// <item>corrección de la base de tiempo: tiempo = crudo·(1 + ppm·10⁻⁶), frecuencia = cruda / (1 + ppm·10⁻⁶); los pulsos
/// no se corrigen. El ppm es el de la configuración aplicada al prepararse la fila y se devuelve con el resultado.</item>
/// </list>
/// </summary>
public sealed class FpgaPulseCounter : IPulseCounter
{
    /// <summary>Margen por defecto sobre T para esperar el <c>!FIN</c>.</summary>
    public static readonly TimeSpan DefaultGateEndMargin = TimeSpan.FromSeconds(3);

    private readonly IFpgaCounterClient _client;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _gateEndMargin;
    private readonly FpgaFilterLimitMonitor? _filterLimitMonitor;
    private FpgaCounterSettings? _prepared;
    private long _gateMilliseconds;

    /// <summary>Crea el adaptador.</summary>
    /// <param name="client">Cliente del contador FPGA.</param>
    /// <param name="timeProvider">Reloj (instante de apertura).</param>
    /// <param name="gateEndMargin">Margen sobre T para esperar el <c>!FIN</c> (por defecto 3 s).</param>
    /// <param name="filterLimitMonitor">Aviso de límite del filtro de ruido (se actualiza con cada <c>FREQ?</c>), o <c>null</c>.</param>
    public FpgaPulseCounter(IFpgaCounterClient client, TimeProvider timeProvider, TimeSpan? gateEndMargin = null, FpgaFilterLimitMonitor? filterLimitMonitor = null)
    {
        _client = client;
        _timeProvider = timeProvider;
        _filterLimitMonitor = filterLimitMonitor;
        _gateEndMargin = gateEndMargin ?? DefaultGateEndMargin;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(_gateEndMargin, TimeSpan.Zero);
        _client.StateChanged += (_, _) => StateChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public event EventHandler? StateChanged;

    /// <inheritdoc />
    public CounterKind Kind => CounterKind.Fpga;

    /// <inheritdoc />
    public string DisplayName => "Contador FPGA";

    /// <inheritdoc />
    public bool IsSimulated => _client.IsSimulated;

    /// <inheritdoc />
    public InstrumentIdentity? Identity => _client.Identity;

    /// <inheritdoc />
    public bool IsReady => NotReadyReason is null;

    /// <inheritdoc />
    public string? NotReadyReason
    {
        get
        {
            if (_client.State == InstrumentConnectionState.Error)
            {
                return (_client.LastError ?? "Falla del contador FPGA.") + " Abre «Conexión contador FPGA» y vuelve a conectar.";
            }

            if (_client.State != InstrumentConnectionState.Connected || _client.AppliedSettings is null)
            {
                return _client.State == InstrumentConnectionState.Connecting
                    ? "El contador FPGA se está conectando…"
                    : "El contador FPGA no está conectado: abre «Conexión contador FPGA» y conéctalo.";
            }

            return _client.Mode switch
            {
                FpgaMode.Manual => "El selector del contador FPGA está en MANUAL: ponlo en AUTO.",
                FpgaMode.Unknown => "Aún no se conoce el modo del contador FPGA: lee su estado en «Conexión contador FPGA».",
                _ when (_client.Alarms & FpgaAlarms.PllUnlocked) != 0 => "El contador FPGA indica que el PLL de 100 MHz perdió el enganche: revisa la placa y borra las alarmas.",
                _ when (_client.Alarms & FpgaAlarms.CounterOverflow) != 0 => "El contador FPGA indica un desborde de contador: borra las alarmas antes de medir.",
                _ => null,
            };
        }
    }

    /// <inheritdoc />
    public async Task PrepareGateAsync(TimeSpan gate, CancellationToken cancellationToken)
    {
        long milliseconds = (long)Math.Round(gate.TotalMilliseconds, MidpointRounding.AwayFromZero);
        if (milliseconds is < 1 or > 2_592_000_000)
        {
            throw new ArgumentOutOfRangeException(nameof(gate), "El contador FPGA admite compuertas de 1 ms a 30 días.");
        }

        _prepared = null;
        FpgaCounterSettings settings = _client.AppliedSettings
            ?? throw new InstrumentException(InstrumentErrorKind.InvalidState, "El contador FPGA no está conectado: abre «Conexión contador FPGA» y conéctalo.");
        FpgaStatus status = await _client.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
        if (status.Mode != FpgaMode.Auto)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, "El selector del contador FPGA está en MANUAL: ponlo en AUTO y vuelve a pulsar Iniciar.");
        }

        // Si la placa se apagó (o recibió *RST), el filtro volvió a 0 y quizá la fuente a la de encendido: se reaplica.
        FpgaChannelSettings reference = await _client.ReadChannelAsync(settings.Reference.Channel, cancellationToken).ConfigureAwait(false);
        FpgaChannelSettings underTest = await _client.ReadChannelAsync(settings.UnderTest.Channel, cancellationToken).ConfigureAwait(false);
        bool mismatch = !SameHardware(reference, settings.Reference) || !SameHardware(underTest, settings.UnderTest);

        // CLR primero: cancela una medición que hubiera quedado abierta (EST = ARM/CONT) y libera la compuerta en el cliente;
        // si no, la reaplicación se rechazaría por «medición en curso» (QA6-002).
        await ClearForPrepareAsync(cancellationToken).ConfigureAwait(false);
        if (mismatch)
        {
            await _client.ApplySettingsAsync(settings, cancellationToken).ConfigureAwait(false);
            await EnsureBoardAppliedAsync(settings, cancellationToken).ConfigureAwait(false);
        }

        _gateMilliseconds = milliseconds;
        _prepared = settings;
    }

    /// <summary>
    /// Vuelve a leer los dos canales con <c>CH?</c> después de reaplicar (QA7-003): una placa que responde <c>OK</c> a los
    /// <c>CH:</c> pero no los aplica mediría con la fuente, el flanco o el filtro equivocados sin que nada lo indique.
    /// </summary>
    /// <param name="settings">Configuración que se acaba de reaplicar.</param>
    /// <param name="cancellationToken">Cancelación.</param>
    /// <exception cref="InstrumentException">Si la placa sigue sin coincidir con la configuración.</exception>
    private async Task EnsureBoardAppliedAsync(FpgaCounterSettings settings, CancellationToken cancellationToken)
    {
        FpgaChannelSettings reference = await _client.ReadChannelAsync(settings.Reference.Channel, cancellationToken).ConfigureAwait(false);
        FpgaChannelSettings underTest = await _client.ReadChannelAsync(settings.UnderTest.Channel, cancellationToken).ConfigureAwait(false);
        if (!SameHardware(reference, settings.Reference) || !SameHardware(underTest, settings.UnderTest))
        {
            throw new InstrumentException(
                InstrumentErrorKind.InvalidState,
                "La placa no aplicó la configuración de los canales (fuente, flanco o filtro de ruido) al comprobarla con CH?, así que no se midió esta fila. Pulsa «Restaurar configuración de la placa» en «Conexión contador FPGA» o desconecta y vuelve a conectar el contador FPGA.");
        }
    }

    /// <inheritdoc />
    public async Task<CounterGateStart> StartGateAsync(CancellationToken cancellationToken)
    {
        if (_prepared is null)
        {
            throw new InstrumentException(InstrumentErrorKind.InvalidState, "Prepara la compuerta del contador FPGA antes de abrirla.");
        }

        (long sent, TimeSpan latency) = await _client.StartGateAsync(_gateMilliseconds, cancellationToken).ConfigureAwait(false);
        DateTimeOffset startedAt = _timeProvider.GetLocalNow() - _timeProvider.GetElapsedTime(sent);
        return new CounterGateStart(CounterKind.Fpga, sent, startedAt, latency);
    }

    /// <inheritdoc />
    public async Task<CounterLiveCounts> ReadLiveCountsAsync(CancellationToken cancellationToken)
    {
        FpgaCounterSettings settings = RequirePrepared();
        FpgaCounts counts = await _client.ReadCountsAsync(cancellationToken).ConfigureAwait(false);
        return new CounterLiveCounts(
            ChannelCount(counts, settings.Reference.Channel),
            ChannelCount(counts, settings.UnderTest.Channel),
            SecondsToTimeSpan(counts.ElapsedSeconds));
    }

    /// <inheritdoc />
    public async Task<CounterGateResult> CompleteGateAsync(CounterGateStart start, TimeSpan gate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(start);
        FpgaCounterSettings settings = RequirePrepared();
        TimeSpan elapsed = _timeProvider.GetElapsedTime(start.Timestamp);
        TimeSpan timeout = gate + _gateEndMargin - elapsed;
        if (timeout < _gateEndMargin)
        {
            timeout = _gateEndMargin;
        }

        (FpgaCounts final, FpgaAlarms alarms) = await _client.WaitForGateEndAsync(timeout, cancellationToken).ConfigureAwait(false);
        if ((alarms & FpgaAlarms.CounterOverflow) != 0)
        {
            throw new InstrumentException(InstrumentErrorKind.InstrumentRejected, "El contador FPGA indicó un desborde de contador durante la medición: esta lectura no vale.");
        }

        if ((alarms & FpgaAlarms.PllUnlocked) != 0)
        {
            throw new InstrumentException(InstrumentErrorKind.InstrumentRejected, "El PLL de 100 MHz del contador FPGA perdió el enganche durante la medición: esta lectura no vale.");
        }

        var warnings = new List<string>();
        if ((alarms & FpgaAlarms.SignalLoss) != 0)
        {
            warnings.Add("Contador FPGA: pérdida de señal en un canal durante la medición (revisa cables y nivel).");
        }

        if ((alarms & (FpgaAlarms.UartReceiveError | FpgaAlarms.InvalidCommand | FpgaAlarms.TransmitBufferFull)) != 0)
        {
            warnings.Add("Contador FPGA: aviso de comunicación serie durante la medición (no afecta al conteo).");
        }

        decimal expectedSeconds = _gateMilliseconds / 1000m;
        if (final.ElapsedSeconds != expectedSeconds)
        {
            warnings.Add(string.Create(
                CultureInfo.CurrentCulture,
                $"Contador FPGA: la compuerta duró {final.ElapsedSeconds} s en lugar de {expectedSeconds} s."));
        }

        double ppm = settings.TimeBaseCorrectionPpm;
        TimeSpan raw = SecondsToTimeSpan(final.ElapsedSeconds);
        TimeSpan corrected = TimeSpan.FromTicks((long)Math.Round(raw.Ticks * CorrectionFactor(ppm), MidpointRounding.AwayFromZero));
        return new CounterGateResult(
            ChannelCount(final, settings.Reference.Channel),
            ChannelCount(final, settings.UnderTest.Channel),
            raw,
            corrected,
            ppm,
            warnings);
    }

    /// <inheritdoc />
    public async Task<CounterFrequencies> MeasureFrequenciesAsync(CancellationToken cancellationToken)
    {
        // Mismo ppm que el de la compuerta de esta fila (el de la configuración con que se preparó).
        FpgaCounterSettings settings = _prepared ?? _client.AppliedSettings
            ?? throw new InstrumentException(InstrumentErrorKind.InvalidState, "El contador FPGA no está conectado.");
        FpgaFrequency reference = await _client.MeasureFrequencyAsync(settings.Reference.Channel, cancellationToken).ConfigureAwait(false);
        FpgaFrequency underTest = await _client.MeasureFrequencyAsync(settings.UnderTest.Channel, cancellationToken).ConfigureAwait(false);

        // Solo avisa (no invalida la fila): una señal cerca del límite del filtro puede perder pulsos.
        _filterLimitMonitor?.Report(settings, reference.Hz, underTest.Hz);
        double factor = CorrectionFactor(settings.TimeBaseCorrectionPpm);
        return new CounterFrequencies(reference.Hz / factor, underTest.Hz / factor);
    }

    /// <inheritdoc />
    public async Task AbortGateAsync()
    {
        _prepared = null;
        try
        {
            // CLR cancela la compuerta sin !FIN. En MAN responde ERR 3: la compuerta seguirá y se limpia al preparar la próxima fila.
            await _client.ClearAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InstrumentException or ObjectDisposedException or InvalidOperationException)
        {
            // Hacer lo posible y no ocultar la causa original del fallo.
        }
    }

    /// <summary>
    /// <c>CLR</c> antes de medir. Si el selector pasó a MANUAL justo después del <c>STAT?</c>, el equipo responde
    /// <c>ERR 3</c>: se explica qué hacer en vez de mostrar el código.
    /// </summary>
    private async Task ClearForPrepareAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _client.ClearAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (InstrumentException ex) when (_client.Mode == FpgaMode.Manual)
        {
            throw new InstrumentException(
                InstrumentErrorKind.InvalidState,
                "El selector del contador FPGA pasó a MANUAL mientras se preparaba la medición: ponlo en AUTO y vuelve a pulsar Iniciar. La configuración de la placa se comprobará otra vez antes de medir.",
                ex);
        }
    }

    /// <summary>Factor de corrección de la base de tiempo: 1 + ppm·10⁻⁶.</summary>
    /// <param name="ppm">Corrección [ppm].</param>
    /// <returns>Factor.</returns>
    public static double CorrectionFactor(double ppm) => 1 + (ppm * 1e-6);

    private static bool SameHardware(FpgaChannelSettings actual, FpgaChannelSettings expected) =>
        actual.Source == expected.Source && actual.Edge == expected.Edge && actual.FilterCycles == expected.FilterCycles;

    private static long ChannelCount(FpgaCounts counts, int channel) => channel switch
    {
        1 => counts.Channel1,
        2 => counts.Channel2,
        3 => counts.Channel3,
        4 => counts.Channel4,
        _ => throw new ArgumentOutOfRangeException(nameof(channel)),
    };

    private static TimeSpan SecondsToTimeSpan(decimal seconds) =>
        TimeSpan.FromTicks((long)decimal.Round(seconds * TimeSpan.TicksPerSecond, MidpointRounding.AwayFromZero));

    private FpgaCounterSettings RequirePrepared() =>
        _prepared ?? throw new InstrumentException(InstrumentErrorKind.InvalidState, "No hay una compuerta preparada en el contador FPGA.");
}
