using Microsoft.Extensions.Options;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Media;

/// <summary>An <see cref="IOptionsMonitor{TOptions}"/> whose change listeners a test fires by hand.</summary>
/// <typeparam name="T">The options type.</typeparam>
/// <param name="value">The first current value.</param>
internal sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    where T : class
{
    private readonly List<Action<T, string?>> listeners = [];

    public T CurrentValue { get; private set; } = value;

    public int ListenerCount
    {
        get
        {
            lock (listeners)
                return listeners.Count;
        }
    }

    public T Get(string? name) => CurrentValue;

    public IDisposable? OnChange(Action<T, string?> listener)
    {
        lock (listeners)
            listeners.Add(listener);

        return new Subscription(this, listener);
    }

    /// <summary>Makes <paramref name="next"/> current and tells every listener.</summary>
    /// <param name="next">The new options.</param>
    public void Set(T next)
    {
        CurrentValue = next;
        Action<T, string?>[] snapshot;
        lock (listeners)
            snapshot = [.. listeners];

        foreach (var listener in snapshot)
            listener(next, null);
    }

    private sealed class Subscription(TestOptionsMonitor<T> owner, Action<T, string?> listener) : IDisposable
    {
        public void Dispose()
        {
            lock (owner.listeners)
                owner.listeners.Remove(listener);
        }
    }
}
