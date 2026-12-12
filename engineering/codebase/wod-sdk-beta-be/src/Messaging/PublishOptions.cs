using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using WoD.Sdk.Beta.Be.Messaging.Serialization;
using WoD.Sdk.Beta.Be.Messaging.Transport;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Buses;

namespace WoD.Sdk.Beta.Be.Messaging;

/// <summary>Holds optional options for <see cref="IEventBus.PublishAsync{TEvent}"/>. Transport hints are abstract — each adapter maps them to its native mechanism or ignores them.</summary>
public sealed record PublishOptions
{
    /// <summary>Explicit message id (idempotency key). Generated when null.</summary>
    public string? MessageId { get; set; }

    /// <summary>When the event was created, for a restage of an event that already happened (the outbox passes its staged time); the bus clock when null.</summary>
    public DateTimeOffset? OccurredOnUtc { get; set; }

    /// <summary>Correlation id for the business flow.</summary>
    public string? CorrelationId { get; set; }

    /// <summary>Conversation id for a request/response exchange.</summary>
    public string? ConversationId { get; set; }

    /// <summary>Address a reply should be sent to (transport-abstract); null for a one-way message. See <see cref="EventEnvelopeModel.ReplyTo"/>.</summary>
    public string? ReplyTo { get; set; }

    /// <summary>Id of the event that caused this one.</summary>
    public string? CausationId { get; set; }

    /// <summary>Delay before the event becomes deliverable (scheduled delivery).</summary>
    public TimeSpan? Delay { get; set; }

    /// <summary>Partition / ordering key (transport-abstract).</summary>
    public string? PartitionKey { get; set; }

    /// <summary>Persist the message so it survives a broker restart (transport-abstract).</summary>
    public bool? Durable { get; set; }

    /// <summary>Relative priority hint (transport-abstract).</summary>
    public int? Priority { get; set; }

    /// <summary>Time-to-live after which the message expires undelivered (transport-abstract).</summary>
    public TimeSpan? TimeToLive { get; set; }

    /// <summary>Custom headers to attach.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; set; }
}
