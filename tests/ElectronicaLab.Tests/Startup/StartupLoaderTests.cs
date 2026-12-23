using System.Collections.Concurrent;
using ElectronicaLab.Application.Options;
using ElectronicaLab.Application.Startup;
using ElectronicaLab.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ElectronicaLab.Tests.Startup;

public sealed class StartupLoaderTests
{
    private readonly ManualTimeProvider _clock = new() { AutoAdvanceTimers = true };

    private StartupLoader CreateLoader(double minimumSeconds, params IStartupTask[] tasks) =>
        new(tasks, _clock, Options.Create(new StartupOptions { MinimumLoadingSeconds = minimumSeconds }), NullLogger<StartupLoader>.Instance);

    private static IStartupTask Task(int order, string description, bool critical = true, Exception? failure = null, List<string>? log = null)
    {
        IStartupTask task = Substitute.For<IStartupTask>();
        task.Order.Returns(order);
        task.Weight.Returns(1);
        task.Description.Returns(description);
        task.IsCritical.Returns(critical);
        task.ExecuteAsync(Arg.Any<CancellationToken>()).Returns(_ =>
        {
            log?.Add(description);
            return failure is null ? System.Threading.Tasks.Task.CompletedTask : System.Threading.Tasks.Task.FromException(failure);
        });
        return task;
    }

    /// <summary>Receptor de progreso síncrono (Progress&lt;T&gt; publicaría en otro hilo).</summary>
    private sealed class RecordingProgress : IProgress<LoadingProgress>
    {
        public ConcurrentQueue<LoadingProgress> Reports { get; } = new();

        public void Report(LoadingProgress value) => Reports.Enqueue(value);
    }

    [Fact]
    public async Task LoadAsync_FastTasks_LastsAtLeastTheMinimumTime()
    {
        // Arrange
        StartupLoader loader = CreateLoader(3, Task(1, "A"), Task(2, "B"));
        long start = _clock.GetTimestamp();

        // Act
        StartupResult result = await loader.LoadAsync(new RecordingProgress());

        // Assert
        Assert.True(result.Succeeded);
        Assert.True(_clock.GetElapsedTime(start) >= TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task LoadAsync_ReportsMonotonicProgressEndingAtOneHundred()
    {
        // Arrange
        var progress = new RecordingProgress();
        StartupLoader loader = CreateLoader(1, Task(1, "Verificando…"), Task(2, "Conectando…"));

        // Act
        await loader.LoadAsync(progress);

        // Assert
        double[] values = progress.Reports.Select(report => report.Percent).ToArray();
        Assert.NotEmpty(values);
        Assert.All(values.Zip(values.Skip(1)), pair => Assert.True(pair.Second >= pair.First));
        Assert.Equal(100, values[^1]);
        Assert.Contains(progress.Reports, report => report.Message == "Verificando…");
        Assert.Equal(StartupLoader.ReadyMessage, progress.Reports.Last().Message);
    }

    [Fact]
    public async Task LoadAsync_RunsTasksInOrder()
    {
        // Arrange
        var log = new List<string>();
        StartupLoader loader = CreateLoader(0, Task(30, "C", log: log), Task(10, "A", log: log), Task(20, "B", log: log));

        // Act
        await loader.LoadAsync(new RecordingProgress());

        // Assert
        string[] expected = ["A", "B", "C"];
        Assert.Equal(expected, log);
    }

    [Fact]
    public async Task LoadAsync_CriticalTaskFails_StopsAndReportsStep()
    {
        // Arrange
        var log = new List<string>();
        StartupLoader loader = CreateLoader(0,
            Task(1, "Integridad", failure: new InvalidOperationException("dañada"), log: log),
            Task(2, "Después", log: log));

        // Act
        StartupResult result = await loader.LoadAsync(new RecordingProgress());

        // Assert
        Assert.False(result.Succeeded);
        Assert.Equal("Integridad", result.FailedStep);
        Assert.DoesNotContain("Después", log);
    }

    [Fact]
    public async Task LoadAsync_NonCriticalTaskFails_ContinuesWithWarning()
    {
        // Arrange
        StartupLoader loader = CreateLoader(0,
            Task(1, "Auditoría", critical: false, failure: new InvalidOperationException("rota")),
            Task(2, "Conectar"));

        // Act
        StartupResult result = await loader.LoadAsync(new RecordingProgress());

        // Assert
        Assert.True(result.Succeeded);
        string[] expected = ["Auditoría"];
        Assert.Equal(expected, result.Warnings);
    }

    [Fact]
    public async Task LoadAsync_Cancelled_Throws()
    {
        // Arrange
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        StartupLoader loader = CreateLoader(0, Task(1, "A"));

        // Act / Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loader.LoadAsync(new RecordingProgress(), cancellation.Token));
    }
}
