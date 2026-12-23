using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;

namespace ElectronicaLab.Application.Series;

/// <summary>
/// Mide una fila con uno o dos contadores (ADR 0012, plan §5). Por contador, un pipeline independiente:
/// <list type="number">
/// <item>preparar (todos en paralelo);</item>
/// <item>abrir: los <c>StartGateAsync</c> se lanzan cada uno en su tarea, uno tras otro sin esperar entre ellos, para que
/// los dos comandos salgan con pocos ms de diferencia;</item>
/// <item>mientras falte tiempo (reloj del PC desde su propia apertura), lectura en vivo cada <see cref="PollInterval"/>;</item>
/// <item>terminar (FCA3100: <c>TOT:GATE OFF</c> a los T s; FPGA: <c>!FIN</c>);</item>
/// <item>frecuencias.</item>
/// </list>
/// Un fallo de comunicación de un contador (<see cref="InstrumentException"/>) aborta solo su compuerta y queda en su
/// <see cref="CounterRowOutcome"/>; el otro sigue. La cancelación («Parar») aborta todas las compuertas y lanza
/// <see cref="OperationCanceledException"/>. Con un solo FCA3100 envía exactamente la secuencia SCPI de
/// <see cref="Fca3100RowAcquirer"/>.
/// </summary>
public sealed class MultiCounterRowAcquirer : IMultiCounterRowAcquirer
{
    /// <summary>Cada cuánto se consulta el conteo en vivo (igual que <see cref="Fca3100RowAcquirer.PollInterval"/>).</summary>
    public static readonly TimeSpan PollInterval = Fca3100RowAcquirer.PollInterval;

    private readonly Dictionary<CounterKind, IPulseCounter> _counters;
    private readonly TimeProvider _timeProvider;

    /// <summary>Crea el orquestador.</summary>
    /// <param name="counters">Contadores registrados (uno por <see cref="CounterKind"/>).</param>
    /// <param name="timeProvider">Reloj (lecturas en vivo y diferencia de arranque).</param>
    /// <exception cref="ArgumentException">Si hay dos contadores del mismo tipo.</exception>
    public MultiCounterRowAcquirer(IEnumerable<IPulseCounter> counters, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(counters);
        _counters = [];
        foreach (IPulseCounter counter in counters)
        {
            if (!_counters.TryAdd(counter.Kind, counter))
            {
                throw new ArgumentException($"Hay dos contadores registrados de tipo {counter.Kind}.", nameof(counters));
            }
        }

        _timeProvider = timeProvider;
    }

    /// <summary>Contadores registrados.</summary>
    public IReadOnlyCollection<CounterKind> RegisteredCounters => _counters.Keys;

    /// <summary>Diferencia de arranque FPGA − FCA3100 [ms] entre dos timestamps del <see cref="TimeProvider"/>.</summary>
    /// <param name="timeProvider">Reloj con que se tomaron.</param>
    /// <param name="fca3100Timestamp">Apertura del FCA3100.</param>
    /// <param name="fpgaTimestamp">Apertura del FPGA.</param>
    /// <returns>Milisegundos (negativo si el FPGA abrió antes).</returns>
    public static double StartSkewMilliseconds(TimeProvider timeProvider, long fca3100Timestamp, long fpgaTimestamp)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        return (fpgaTimestamp - fca3100Timestamp) * 1000.0 / timeProvider.TimestampFrequency;
    }

    /// <inheritdoc />
    public async Task<MultiCounterRowAcquisition> AcquireAsync(
        IReadOnlyList<CounterKind> counters,
        TimeSpan gate,
        Action<CounterRowProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        List<IPulseCounter> selected = Resolve(counters);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(gate, TimeSpan.Zero);
        cancellationToken.ThrowIfCancellationRequested();
        var states = selected.Select(counter => new CounterRun(counter)).ToArray();
        try
        {
            // 1. Preparar todos a la vez (lo lento: configuración, registros a cero, alarmas).
            await Task.WhenAll(states.Select(state => CaptureAsync(state, () => state.Counter.PrepareGateAsync(gate, cancellationToken)))).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // 2. Abrir: cada apertura en su propia tarea para que ninguna espere a la otra (objetivo < 20 ms de diferencia).
            CounterRun[] ready = states.Where(state => state.Failure is null).ToArray();
            Task[] starts = ready
                .Select(state => Task.Run(() => CaptureAsync(state, async () => state.Start = await state.Counter.StartGateAsync(cancellationToken).ConfigureAwait(false)), CancellationToken.None))
                .ToArray();
            await Task.WhenAll(starts).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            // 3–5. Cada contador con compuerta abierta sigue por su cuenta hasta las frecuencias.
            await Task.WhenAll(states
                .Where(state => state.Start is not null && state.Failure is null)
                .Select(state => CaptureAsync(state, () => RunGateAsync(state, gate, onProgress, cancellationToken)))).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException)
        {
            // «Parar»: ninguna compuerta puede quedar abierta y la fila se descarta en los dos contadores.
            await AbortAllAsync(states).ConfigureAwait(false);
            throw;
        }
        catch
        {
            // Error de programación (no de un equipo): se cierran las compuertas y no se oculta la causa.
            await AbortAllAsync(states).ConfigureAwait(false);
            throw;
        }

        if (states.FirstOrDefault(state => state.Unexpected is not null) is { Unexpected: { } unexpected })
        {
            await AbortAllAsync(states).ConfigureAwait(false);
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(unexpected).Throw();
        }

        CounterGateStart? fca = states.FirstOrDefault(state => state.Counter.Kind == CounterKind.Fca3100)?.Start;
        CounterGateStart? fpga = states.FirstOrDefault(state => state.Counter.Kind == CounterKind.Fpga)?.Start;
        double? skew = fca is not null && fpga is not null ? StartSkewMilliseconds(_timeProvider, fca.Timestamp, fpga.Timestamp) : null;
        return new MultiCounterRowAcquisition(states.Select(state => state.ToOutcome()).ToList(), skew);
    }

    private static async Task AbortAllAsync(IEnumerable<CounterRun> states) =>
        await Task.WhenAll(states.Select(state => state.Counter.AbortGateAsync())).ConfigureAwait(false);

    // Ejecuta un paso de un contador: un fallo del equipo queda en su estado (y se aborta su compuerta); la cancelación
    // y los errores de programación se propagan a quien orquesta.
    private static async Task CaptureAsync(CounterRun state, Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
        }
        catch (InstrumentException ex)
        {
            state.Failure = ex;
            await state.Counter.AbortGateAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            state.Unexpected = ex;
        }
    }

    private List<IPulseCounter> Resolve(IReadOnlyList<CounterKind> counters)
    {
        ArgumentNullException.ThrowIfNull(counters);
        if (counters.Count == 0)
        {
            throw new ArgumentException("Indica al menos un contador.", nameof(counters));
        }

        if (counters.Distinct().Count() != counters.Count)
        {
            throw new ArgumentException("Un contador no puede aparecer dos veces en la misma fila.", nameof(counters));
        }

        var result = new List<IPulseCounter>(counters.Count);
        foreach (CounterKind kind in counters)
        {
            result.Add(_counters.TryGetValue(kind, out IPulseCounter? counter)
                ? counter
                : throw new ArgumentException($"El contador {kind} no está registrado.", nameof(counters)));
        }

        return result;
    }

    private async Task RunGateAsync(CounterRun state, TimeSpan gate, Action<CounterRowProgress>? onProgress, CancellationToken cancellationToken)
    {
        IPulseCounter counter = state.Counter;
        CounterGateStart start = state.Start!;
        while (true)
        {
            TimeSpan remaining = gate - _timeProvider.GetElapsedTime(start.Timestamp);
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            // Task.Delay trunca a ms enteros: con menos de 1 ms volvería sin esperar. Se redondea hacia arriba.
            TimeSpan wait = remaining < PollInterval ? TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds)) : PollInterval;
            await Task.Delay(wait, _timeProvider, cancellationToken).ConfigureAwait(false);
            TimeSpan elapsed = _timeProvider.GetElapsedTime(start.Timestamp);
            if (elapsed < gate)
            {
                CounterLiveCounts live = await counter.ReadLiveCountsAsync(cancellationToken).ConfigureAwait(false);
                onProgress?.Invoke(new CounterRowProgress(counter.Kind, new RowProgress(live.ReferencePulses, live.UnderTestPulses, elapsed, gate - elapsed)));
            }
        }

        CounterGateResult result = await counter.CompleteGateAsync(start, gate, cancellationToken).ConfigureAwait(false);
        state.Gate = result;
        onProgress?.Invoke(new CounterRowProgress(counter.Kind, new RowProgress(result.ReferencePulses, result.UnderTestPulses, result.Duration, TimeSpan.Zero)));

        // Al terminar el conteo se piden las frecuencias: primero el patrón y luego el IBP.
        state.Frequencies = await counter.MeasureFrequenciesAsync(cancellationToken).ConfigureAwait(false);
    }

    private sealed class CounterRun(IPulseCounter counter)
    {
        public IPulseCounter Counter { get; } = counter;

        public CounterGateStart? Start { get; set; }

        public CounterGateResult? Gate { get; set; }

        public CounterFrequencies? Frequencies { get; set; }

        public InstrumentException? Failure { get; set; }

        public Exception? Unexpected { get; set; }

        public CounterRowOutcome ToOutcome()
        {
            if (Failure is not null || Gate is null || Frequencies is null)
            {
                return new CounterRowOutcome(
                    Counter.Kind,
                    null,
                    null,
                    Start,
                    Failure?.Message ?? $"{Counter.DisplayName}: la fila no se completó.",
                    Failure?.Kind ?? InstrumentErrorKind.InvalidState);
            }

            var acquisition = new RowAcquisition(Gate.ReferencePulses, Gate.UnderTestPulses, Gate.Duration, Frequencies.ReferenceHz, Frequencies.UnderTestHz);
            return new CounterRowOutcome(Counter.Kind, acquisition, Gate, Start, null, null);
        }
    }
}
