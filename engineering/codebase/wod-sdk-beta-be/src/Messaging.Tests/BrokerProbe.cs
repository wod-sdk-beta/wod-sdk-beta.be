using System.Collections.Concurrent;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Services;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>An event whose handler records each delivery in the host's <see cref="BrokerProbe"/> and fails as the probe says.</summary>
public sealed record BrokerProbeEvent : IEvent
{
    /// <summary>Gets the event's payload value.</summary>
    public required string Value { get; init; }
}

/// <summary>
/// Handles <see cref="BrokerProbeEvent"/> by handing the delivery to the host's <see cref="BrokerProbe"/>. The probe is pulled from the provider,
/// because this handler is scanned into every host in the assembly and most of them register none.
/// </summary>
public sealed class BrokerProbeHandler(IServiceProvider services) : IEventHandler<BrokerProbeEvent>
{
    public ValueTask HandleAsync(EventContext<BrokerProbeEvent> context, CancellationToken cancellationToken)
    {
        (services.GetService(typeof(BrokerProbe)) as BrokerProbe)?.Handle(context.Envelope);
        return ValueTask.CompletedTask;
    }
}

/// <summary>What one delivery of a <see cref="BrokerProbeEvent"/> looked like to the handler.</summary>
/// <param name="At">When the handler ran.</param>
/// <param name="MessageId">The delivery's message id.</param>
/// <param name="DeliveryCount">The count the receiver reported.</param>
/// <param name="Headers">The delivery's headers.</param>
public sealed record BrokerProbeRun(DateTimeOffset At, string MessageId, int DeliveryCount, IReadOnlyDictionary<string, string> Headers);

/// <summary>One host's record of its probe handler's runs; throws on the first <c>failures</c> runs, and <see cref="int.MaxValue"/> fails every run a test can make.</summary>
/// <param name="failures">How many runs throw before the handler succeeds.</param>
public sealed class BrokerProbe(int failures = 0)
{
    private readonly ConcurrentQueue<BrokerProbeRun> _runs = new();
    private int _failuresLeft = failures;

    /// <summary>Gets the runs in the order they happened.</summary>
    public IReadOnlyCollection<BrokerProbeRun> Runs => _runs;

    /// <summary>Records one delivery, then throws while failures are left.</summary>
    /// <param name="envelope">The delivered envelope.</param>
    public void Handle(EventEnvelopeModel envelope)
    {
        _runs.Enqueue(new BrokerProbeRun(DateTimeOffset.UtcNow, envelope.MessageId, envelope.DeliveryCount, envelope.Headers));
        if (Interlocked.Decrement(ref _failuresLeft) >= 0)
            throw new InvalidOperationException("probe failure");
    }
}

/// <summary>
/// One host's record of how its consume pipeline settled each delivery, registered in place of the meter. The outcome counter's tags
/// carry no host and a RabbitMQ delivery's destination is its routing key, so only a recorder inside the host can say what one service did with a delivery.
/// </summary>
public sealed class BrokerOutcomes : IMessagingMetricsService
{
    private readonly ConcurrentQueue<ConsumeOutcome> _outcomes = new();

    /// <summary>Gets the outcomes in the order the pipeline recorded them.</summary>
    public IReadOnlyCollection<ConsumeOutcome> Outcomes => _outcomes;

    /// <inheritdoc />
    public void RecordConsumed(string destination, Type eventType, ConsumeOutcome outcome) => _outcomes.Enqueue(outcome);

    /// <inheritdoc />
    public void RecordPublished(string destination, Type eventType)
    {
    }

    /// <inheritdoc />
    public void RecordConsumeDuration(string destination, Type eventType, TimeSpan elapsed)
    {
    }

    /// <inheritdoc />
    public void RecordDeadLettered(string destination, Type eventType, Exception? exception)
    {
    }

    /// <inheritdoc />
    public void RecordRetried(string destination, Type eventType)
    {
    }

    /// <inheritdoc />
    public IDisposable TrackInFlight(Func<int> probe) => new NoProbe();

    private sealed class NoProbe : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
