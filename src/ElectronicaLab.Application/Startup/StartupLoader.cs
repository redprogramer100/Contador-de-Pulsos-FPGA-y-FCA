using ElectronicaLab.Application.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Application.Startup;

/// <summary>
/// Ejecuta los pasos de arranque en orden, informa progreso ponderado y garantiza la duración mínima configurada.
/// El progreso mostrado nunca va por delante del trabajo real: mientras corren los pasos se limita también por el
/// tiempo transcurrido, y solo al terminar todo se anima lo que falte hasta 100 %.
/// </summary>
public sealed partial class StartupLoader : IStartupLoader
{
    /// <summary>Intervalo de animación del progreso restante.</summary>
    public static readonly TimeSpan AnimationStep = TimeSpan.FromMilliseconds(50);

    /// <summary>Porcentaje máximo.</summary>
    public const double CompletePercent = 100.0;

    /// <summary>Mensaje final.</summary>
    public const string ReadyMessage = "Listo";

    private readonly IReadOnlyList<IStartupTask> _tasks;
    private readonly TimeProvider _timeProvider;
    private readonly StartupOptions _options;
    private readonly ILogger<StartupLoader> _logger;

    /// <summary>Crea el cargador.</summary>
    /// <param name="tasks">Pasos registrados en DI.</param>
    /// <param name="timeProvider">Reloj.</param>
    /// <param name="options">Opciones (duración mínima).</param>
    /// <param name="logger">Log técnico.</param>
    public StartupLoader(IEnumerable<IStartupTask> tasks, TimeProvider timeProvider, IOptions<StartupOptions> options, ILogger<StartupLoader> logger)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(options);
        _tasks = tasks.OrderBy(task => task.Order).ToList();
        _timeProvider = timeProvider;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<StartupResult> LoadAsync(IProgress<LoadingProgress> progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        long started = _timeProvider.GetTimestamp();
        TimeSpan minimum = TimeSpan.FromSeconds(_options.MinimumLoadingSeconds);
        double totalWeight = Math.Max(_tasks.Sum(task => Math.Max(task.Weight, 0)), double.Epsilon);
        double completedWeight = 0;
        double lastReported = 0;
        var warnings = new List<string>();

        void Report(double realPercent, string message)
        {
            double timePercent = minimum > TimeSpan.Zero
                ? _timeProvider.GetElapsedTime(started) / minimum * CompletePercent
                : CompletePercent;
            double shown = Math.Clamp(Math.Min(realPercent, timePercent), lastReported, CompletePercent);
            lastReported = shown;
            progress.Report(new LoadingProgress(shown, message));
        }

        foreach (IStartupTask task in _tasks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Report(completedWeight / totalWeight * CompletePercent, task.Description);
            try
            {
                await Task.Run(() => task.ExecuteAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Se captura todo a propósito: un paso no debe tumbar la app; el detalle técnico solo va al log.
                LogStepFailed(ex, task.Description, task.IsCritical);
                if (task.IsCritical)
                {
                    return new StartupResult(false, task.Description, warnings);
                }

                warnings.Add(task.Description);
            }

            completedWeight += Math.Max(task.Weight, 0);
            Report(completedWeight / totalWeight * CompletePercent, task.Description);
        }

        await AnimateRemainingAsync(progress, started, minimum, lastReported, cancellationToken).ConfigureAwait(false);
        TimeSpan totalElapsed = _timeProvider.GetElapsedTime(started);
        LogCompleted(totalElapsed, warnings.Count);
        return new StartupResult(true, null, warnings);
    }

    private async Task AnimateRemainingAsync(IProgress<LoadingProgress> progress, long started, TimeSpan minimum, double lastReported, CancellationToken cancellationToken)
    {
        double shown = lastReported;
        while (_timeProvider.GetElapsedTime(started) < minimum)
        {
            double timePercent = _timeProvider.GetElapsedTime(started) / minimum * CompletePercent;
            shown = Math.Clamp(timePercent, shown, CompletePercent);
            progress.Report(new LoadingProgress(shown, "Preparando el panel…"));
            await Task.Delay(AnimationStep, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        progress.Report(new LoadingProgress(CompletePercent, ReadyMessage));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Falló el paso de arranque «{Step}» (crítico: {IsCritical}).")]
    private partial void LogStepFailed(Exception exception, string step, bool isCritical);

    [LoggerMessage(Level = LogLevel.Information, Message = "Carga completada en {Elapsed} con {WarningCount} avisos.")]
    private partial void LogCompleted(TimeSpan elapsed, int warningCount);
}
