namespace Metia.Tests.Services;

internal sealed class FakeTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private readonly List<FakeTimer> _timers = [];
    private DateTimeOffset _utcNow;

    public FakeTimeProvider(DateTimeOffset? initialUtcNow = null)
    {
        _utcNow = initialUtcNow ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync)
        {
            return _utcNow;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new FakeTimer(this, callback, state);
        lock (_sync)
        {
            _timers.Add(timer);
            timer.SetScheduleLocked(_utcNow, dueTime, period);
        }

        return timer;
    }

    public void Advance(TimeSpan delta)
    {
        if (delta < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(delta), "Cannot advance time backwards.");

        DateTimeOffset targetTime;
        lock (_sync)
        {
            _utcNow += delta;
            targetTime = _utcNow;
        }

        while (true)
        {
            List<(TimerCallback Callback, object? State)> due = [];
            lock (_sync)
            {
                foreach (var timer in _timers)
                {
                    if (timer.TryTakeDueLocked(targetTime, out var callback, out var state))
                        due.Add((callback, state));
                }
            }

            if (due.Count == 0)
                break;

            foreach (var (callback, state) in due)
                callback(state);
        }
    }

    private void RemoveTimer(FakeTimer timer)
    {
        lock (_sync)
        {
            _timers.Remove(timer);
        }
    }

    private sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
    {
        private DateTimeOffset? _dueAtUtc;
        private TimeSpan _period = Timeout.InfiniteTimeSpan;
        private bool _disposed;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (owner._sync)
            {
                if (_disposed)
                    return false;

                SetScheduleLocked(owner._utcNow, dueTime, period);
                return true;
            }
        }

        public void SetScheduleLocked(DateTimeOffset now, TimeSpan dueTime, TimeSpan period)
        {
            if (_disposed || dueTime == Timeout.InfiniteTimeSpan)
            {
                _dueAtUtc = null;
                _period = Timeout.InfiniteTimeSpan;
                return;
            }

            _dueAtUtc = now + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            _period = period;
        }

        public bool TryTakeDueLocked(DateTimeOffset now, out TimerCallback timerCallback, out object? timerState)
        {
            if (!_disposed && _dueAtUtc is { } due && due <= now)
            {
                timerCallback = callback;
                timerState = state;
                _dueAtUtc = _period > TimeSpan.Zero && _period != Timeout.InfiniteTimeSpan
                    ? due + _period
                    : null;
                return true;
            }

            timerCallback = null!;
            timerState = null;
            return false;
        }

        public void Dispose()
        {
            lock (owner._sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _dueAtUtc = null;
            }

            owner.RemoveTimer(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
