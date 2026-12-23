using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Instruments.Counters;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>
/// Adquisidor guionizado de varios contadores: cada llamada consume el siguiente paso de la cola (o devuelve una fila normal
/// para cada contador pedido si está vacía). Los pasos «de un contador» (<see cref="Enqueue(Func{Action{RowProgress}?, CancellationToken, Task{RowAcquisition}})"/>)
/// dan el mismo resultado a todos los contadores pedidos; una <see cref="InstrumentException"/> se convierte en un fallo de
/// cada uno (como hace <see cref="MultiCounterRowAcquirer"/>). Los pasos por contador se ponen con <see cref="EnqueueOutcomes"/>.
/// </summary>
internal sealed class ScriptedRowAcquirer : IMultiCounterRowAcquirer
{
    public static readonly RowAcquisition NormalRow = new(30_000, 30_090, TimeSpan.FromSeconds(120), 250, 250.75);

    /// <summary>Fila normal del contador FPGA (unos pulsos distintos para distinguirla del FCA3100).</summary>
    public static readonly RowAcquisition NormalFpgaRow = new(30_003, 30_093, TimeSpan.FromSeconds(120), 250.001, 250.751);

    /// <summary>Diferencia de arranque que devuelve el guion con dos contadores [ms].</summary>
    public const double ScriptedStartSkewMilliseconds = 3.4;

    public const string CommunicationFailureMessage = "Falla de comunicación VISA (simulada): cable desconectado.";

    private readonly Queue<Func<IReadOnlyList<CounterKind>, Action<CounterRowProgress>?, CancellationToken, Task<MultiCounterRowAcquisition>>> _steps = new();
    private readonly List<IReadOnlyList<CounterKind>> _requests = [];
    private readonly object _sync = new();
    private int _calls;
    private TaskCompletionSource _called = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Contadores pedidos en cada llamada, en orden.</summary>
    public IReadOnlyList<IReadOnlyList<CounterKind>> Requests
    {
        get
        {
            lock (_sync)
            {
                return [.. _requests];
            }
        }
    }

    /// <summary>Paso que no termina hasta que se cancele («Parar»).</summary>
    public static async Task<RowAcquisition> WaitForCancellation(Action<RowProgress>? progress, CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        return NormalRow;
    }

    /// <summary>Paso que falla como un cable desenchufado.</summary>
    public static Task<RowAcquisition> CommunicationFailure(Action<RowProgress>? progress, CancellationToken token) =>
        Task.FromException<RowAcquisition>(new InstrumentException(InstrumentErrorKind.Communication, CommunicationFailureMessage));

    /// <summary>Resultado correcto de un contador.</summary>
    public static CounterRowOutcome Success(CounterKind counter, RowAcquisition? acquisition = null, double ppm = 0)
    {
        RowAcquisition row = acquisition ?? (counter == CounterKind.Fpga ? NormalFpgaRow : NormalRow);
        var gate = new CounterGateResult(row.ReferencePulses, row.UnderTestPulses, row.GateDuration, row.GateDuration, ppm, []);
        var start = new CounterGateStart(counter, 0, DateTimeOffset.UnixEpoch, TimeSpan.Zero);
        return new CounterRowOutcome(counter, row, gate, start, null, null);
    }

    /// <summary>Fallo de comunicación de un contador.</summary>
    public static CounterRowOutcome Failure(CounterKind counter, string message = CommunicationFailureMessage) =>
        new(counter, null, null, null, message, InstrumentErrorKind.Communication);

    /// <summary>Paso de un contador (el mismo resultado para todos los contadores pedidos).</summary>
    public void Enqueue(Func<Action<RowProgress>?, CancellationToken, Task<RowAcquisition>> step) =>
        EnqueueStep(async (counters, progress, token) =>
        {
            Action<RowProgress>? single = progress is null ? null : value => { foreach (CounterKind counter in counters) { progress(new CounterRowProgress(counter, value)); } };
            try
            {
                RowAcquisition row = await step(single, token);
                return new MultiCounterRowAcquisition(counters.Select(counter => Success(counter, row)).ToList(), counters.Count > 1 ? ScriptedStartSkewMilliseconds : null);
            }
            catch (InstrumentException ex)
            {
                return new MultiCounterRowAcquisition(counters.Select(counter => Failure(counter, ex.Message) with { FailureKind = ex.Kind }).ToList(), null);
            }
        });

    public void EnqueueResult(RowAcquisition result) => Enqueue((_, _) => Task.FromResult(result));

    /// <summary>Paso con un resultado por contador (solo se devuelven los contadores pedidos; los que falten, correctos).</summary>
    public void EnqueueOutcomes(params CounterRowOutcome[] outcomes) =>
        EnqueueStep((counters, _, _) =>
        {
            List<CounterRowOutcome> result = counters
                .Select(counter => outcomes.FirstOrDefault(outcome => outcome.Counter == counter) ?? Success(counter))
                .ToList();
            double? skew = counters.Count > 1 && result.All(outcome => outcome.Succeeded) ? ScriptedStartSkewMilliseconds : null;
            return Task.FromResult(new MultiCounterRowAcquisition(result, skew));
        });

    public async Task WaitUntilCalledAsync(int calls)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (Calls < calls)
        {
            Task called;
            lock (_sync)
            {
                called = _called.Task;
            }

            await called.WaitAsync(timeout.Token);
        }
    }

    public Task<MultiCounterRowAcquisition> AcquireAsync(
        IReadOnlyList<CounterKind> counters,
        TimeSpan gate,
        Action<CounterRowProgress>? onProgress,
        CancellationToken cancellationToken)
    {
        Func<IReadOnlyList<CounterKind>, Action<CounterRowProgress>?, CancellationToken, Task<MultiCounterRowAcquisition>>? step;
        TaskCompletionSource called;
        lock (_sync)
        {
            step = _steps.Count > 0 ? _steps.Dequeue() : null;
            _requests.Add([.. counters]);
            Interlocked.Increment(ref _calls);
            called = _called;
            _called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        called.TrySetResult();
        return step is null
            ? Task.FromResult(new MultiCounterRowAcquisition(counters.Select(counter => Success(counter)).ToList(), counters.Count > 1 ? ScriptedStartSkewMilliseconds : null))
            : step(counters, onProgress, cancellationToken);
    }

    private void EnqueueStep(Func<IReadOnlyList<CounterKind>, Action<CounterRowProgress>?, CancellationToken, Task<MultiCounterRowAcquisition>> step)
    {
        lock (_sync)
        {
            _steps.Enqueue(step);
        }
    }
}
