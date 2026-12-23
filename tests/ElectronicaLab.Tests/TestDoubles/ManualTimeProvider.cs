namespace ElectronicaLab.Tests.TestDoubles;

/// <summary>
/// Reloj falso propio (ADR 0005: sin dependencia de FakeTimeProvider). El tiempo solo avanza con <see cref="Advance"/>.
/// Con <see cref="AutoAdvanceTimers"/> = <c>true</c>, cada temporizador creado (p. ej. por <c>Task.Delay</c>) adelanta el
/// reloj su tiempo de espera y se dispara al momento: las esperas son instantáneas pero el tiempo "virtual" se respeta.
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _utcNow;
    private long _timestamp;

    public ManualTimeProvider(DateTimeOffset? start = null)
    {
        _utcNow = start ?? new DateTimeOffset(2026, 11, 5, 12, 0, 0, TimeSpan.Zero);
    }

    public bool AutoAdvanceTimers { get; set; }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
        {
            return _utcNow;
        }
    }

    public override long GetTimestamp()
    {
        lock (_sync)
        {
            return _timestamp;
        }
    }

    public void Advance(TimeSpan delta)
    {
        List<ManualTimer> due;
        lock (_sync)
        {
            _utcNow += delta;
            _timestamp += delta.Ticks;
            due = _timers.Where(timer => timer.DueTimestamp is { } dueAt && dueAt <= _timestamp).ToList();
        }

        foreach (ManualTimer timer in due)
        {
            timer.Fire();
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state);
        if (AutoAdvanceTimers)
        {
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                Advance(dueTime);

                // Asíncrono para que el llamador termine de construir su estado antes del disparo.
                ThreadPool.QueueUserWorkItem(_ => callback(state));
            }

            return timer;
        }

        lock (_sync)
        {
            _timers.Add(timer);
        }

        timer.Change(dueTime, period);
        return timer;
    }

    private void Remove(ManualTimer timer)
    {
        lock (_sync)
        {
            _timers.Remove(timer);
        }
    }

    private sealed class ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private TimeSpan _period = Timeout.InfiniteTimeSpan;

        public long? DueTimestamp { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _period = period;
            DueTimestamp = dueTime == Timeout.InfiniteTimeSpan ? null : owner.GetTimestamp() + dueTime.Ticks;
            return true;
        }

        public void Fire()
        {
            DueTimestamp = _period == Timeout.InfiniteTimeSpan || _period == TimeSpan.Zero ? null : owner.GetTimestamp() + _period.Ticks;
            callback(state);
        }

        public void Dispose() => owner.Remove(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
