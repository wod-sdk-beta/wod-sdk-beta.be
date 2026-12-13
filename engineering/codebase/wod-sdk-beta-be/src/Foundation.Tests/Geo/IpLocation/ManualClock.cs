namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.IpLocation;

/// <summary>A clock the test moves explicitly; its timers fire only when the test calls <see cref="FireTimers"/>.</summary>
/// <param name="start">The initial instant.</param>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(callback, state);
        lock (_timers)
        {
            _timers.Add(timer);
        }

        return timer;
    }

    public void Advance(TimeSpan by) => _now += by;

    /// <summary>Runs every live timer callback once, on the calling thread, as a due timer would.</summary>
    public void FireTimers()
    {
        ManualTimer[] due;
        lock (_timers)
        {
            due = [.. _timers.Where(timer => !timer.Disposed)];
        }

        foreach (ManualTimer timer in due)
        {
            timer.Fire();
        }
    }

    private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
    {
        public bool Disposed { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period) => true;

        public void Dispose() => Disposed = true;

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
