using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Geo.IpLocation;

/// <summary>Keeps every log entry so a test can wait for one and assert on it.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<(LogLevel Level, int EventId, string Message)> _entries = new();

    public int Count(int eventId) => _entries.Count(entry => entry.EventId == eventId);

    public bool Has(LogLevel level, int eventId) => _entries.Any(entry => entry.Level == level && entry.EventId == eventId);

    public bool HasLevelAtLeast(LogLevel level) => _entries.Any(entry => entry.Level >= level);

    public ILogger CreateLogger(string categoryName) => new Logger(_entries);

    public ILogger<T> For<T>() => new Logger<T>(new Logger(_entries));

    public void Dispose()
    {
    }

    private sealed class Logger<T>(ILogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }

    private sealed class Logger(ConcurrentQueue<(LogLevel Level, int EventId, string Message)> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            entries.Enqueue((logLevel, eventId.Id, formatter(state, exception)));
    }
}
