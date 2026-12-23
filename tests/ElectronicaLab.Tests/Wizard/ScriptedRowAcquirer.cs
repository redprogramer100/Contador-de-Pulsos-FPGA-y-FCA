using ElectronicaLab.Application.Instruments;
using ElectronicaLab.Application.Series;

namespace ElectronicaLab.Tests.Wizard;

/// <summary>
/// Adquisidor guionizado: cada llamada consume el siguiente paso de la cola (o devuelve una fila normal si está vacía).
/// Permite simular una fila que se queda midiendo hasta «Parar», una falla de comunicación o lecturas en vivo.
/// </summary>
internal sealed class ScriptedRowAcquirer : IRowAcquirer
{
    public static readonly RowAcquisition NormalRow = new(30_000, 30_090, TimeSpan.FromSeconds(120), 250, 250.75);

    private readonly Queue<Func<Action<RowProgress>?, CancellationToken, Task<RowAcquisition>>> _steps = new();
    private readonly object _sync = new();
    private int _calls;
    private TaskCompletionSource _called = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Paso que no termina hasta que se cancele («Parar»).</summary>
    public static async Task<RowAcquisition> WaitForCancellation(Action<RowProgress>? progress, CancellationToken token)
    {
        await Task.Delay(Timeout.Infinite, token);
        return NormalRow;
    }

    /// <summary>Paso que falla como un cable desenchufado.</summary>
    public static Task<RowAcquisition> CommunicationFailure(Action<RowProgress>? progress, CancellationToken token) =>
        Task.FromException<RowAcquisition>(new InstrumentException(InstrumentErrorKind.Communication, "Falla de comunicación VISA (simulada): cable desconectado."));

    public void Enqueue(Func<Action<RowProgress>?, CancellationToken, Task<RowAcquisition>> step)
    {
        lock (_sync)
        {
            _steps.Enqueue(step);
        }
    }

    public void EnqueueResult(RowAcquisition result) => Enqueue((_, _) => Task.FromResult(result));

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

    public Task<RowAcquisition> AcquireAsync(TimeSpan gate, Action<RowProgress>? onProgress, CancellationToken cancellationToken)
    {
        Func<Action<RowProgress>?, CancellationToken, Task<RowAcquisition>>? step;
        TaskCompletionSource called;
        lock (_sync)
        {
            step = _steps.Count > 0 ? _steps.Dequeue() : null;
            Interlocked.Increment(ref _calls);
            called = _called;
            _called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        called.TrySetResult();
        return step is null ? Task.FromResult(NormalRow) : step(onProgress, cancellationToken);
    }
}
