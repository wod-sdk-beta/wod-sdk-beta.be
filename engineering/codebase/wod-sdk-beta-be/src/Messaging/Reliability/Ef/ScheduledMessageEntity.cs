using WoD.Sdk.Beta.Be.Data.Abstractions;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Represents an envelope held in the scheduled-message store until it is due.</summary>
public sealed class ScheduledMessageEntity : IEntityWithId<Guid>, IHasTableName
{
    /// <summary>The scheduled-message table name.</summary>
    public static string TableName => "scheduled_messages";

    /// <summary>Row id, made by the SDK.</summary>
    public Guid Id { get; set; }

    /// <summary>The envelope's message id, kept across the hop so the consumer's inbox dedupes a repeat send.</summary>
    public string MessageId { get; set; } = string.Empty;

    /// <summary>The envelope's destination: an endpoint or a type route.</summary>
    public string Destination { get; set; } = string.Empty;

    /// <summary>The <c>IMessageTypeMapper</c> token of the envelope's body type.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The token of the substituted wire type when a send-path transformation replaced the body; else null.</summary>
    public string? WireType { get; set; }

    /// <summary>Format of <see cref="Payload"/>: the staging serializer's content type.</summary>
    public string ContentType { get; set; } = string.Empty;

    /// <summary>The bytes that go on the wire.</summary>
    public byte[] Payload { get; set; } = [];

    /// <summary>Every other envelope field, as camelCase JSON.</summary>
    public string EnvelopeJson { get; set; } = "{}";

    /// <summary>The requested delivery instant (UTC); the park age counts from it.</summary>
    public DateTimeOffset DueAt { get; set; }

    /// <summary>When the relay next claims the row (UTC): <see cref="DueAt"/>, then moved by backoff after a failed relay.</summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>Relay attempts that did not send the row.</summary>
    public int Attempts { get; set; }

    /// <summary>The last relay error, if any.</summary>
    public string? Error { get; set; }

    /// <summary>When the relay gave up on the row (UTC); null while it is live.</summary>
    public DateTimeOffset? ParkedAt { get; set; }

    /// <summary>When the row was stored (UTC).</summary>
    public DateTimeOffset ScheduledAt { get; set; }
}
