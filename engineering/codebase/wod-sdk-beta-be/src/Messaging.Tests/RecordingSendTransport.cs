using System.Collections.Concurrent;
using System.Diagnostics;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>A send transport that keeps every envelope it was given, the trace each send ran in, and can be told to fail like a broker that is down.</summary>
public sealed class RecordingSendTransport : ISendTransport
{
    private readonly ConcurrentQueue<EventEnvelopeModel> _sent = new();
    private readonly ConcurrentQueue<(string? TraceId, string? ParentSpanId)> _traces = new();
    private int _attempted;

    /// <summary>Gets or sets whether a send throws, as it does while the broker is unreachable.</summary>
    public bool Fail { get; set; }

    /// <summary>Gets or sets a hook that runs inside each send that is not failing.</summary>
    public Func<Task>? OnSend { get; set; }

    /// <summary>Gets how many sends were attempted, failed or not.</summary>
    public int Attempted => _attempted;

    /// <summary>Gets the envelopes that were sent.</summary>
    public IReadOnlyCollection<EventEnvelopeModel> Sent => _sent;

    /// <summary>Gets the trace id and parent span id of the ambient activity at each send that got through.</summary>
    public IReadOnlyCollection<(string? TraceId, string? ParentSpanId)> Traces => _traces;

    public async ValueTask SendAsync(EventEnvelopeModel envelope, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _attempted);
        if (Fail)
            throw new InvalidOperationException("broker down");

        if (OnSend is { } hook)
            await hook();

        _traces.Enqueue((Activity.Current?.TraceId.ToHexString(), Activity.Current?.ParentSpanId.ToHexString()));
        _sent.Enqueue(envelope);
    }
}
