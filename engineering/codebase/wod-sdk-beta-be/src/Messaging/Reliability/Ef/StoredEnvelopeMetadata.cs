namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>The envelope fields no column holds; the JSON of a stored envelope.</summary>
/// <param name="OccurredOn">When the event was created.</param>
/// <param name="ReplyTo">The reply address.</param>
/// <param name="CorrelationId">The correlation id.</param>
/// <param name="ConversationId">The conversation id.</param>
/// <param name="CausationId">The causation id.</param>
/// <param name="DeliveryCount">The delivery count the envelope carried.</param>
/// <param name="PartitionKey">The partition key.</param>
/// <param name="Durable">The durability hint.</param>
/// <param name="Priority">The priority hint.</param>
/// <param name="TimeToLive">The time to live, as an ISO-8601 duration.</param>
/// <param name="Headers">The transport headers.</param>
/// <param name="RawBody">True when the envelope carried a <c>RawBody</c>, whatever its wire type; absent in a row written before the flag, which then reads as raw exactly when a wire type is stored.</param>
internal sealed record StoredEnvelopeMetadata(
    DateTimeOffset OccurredOn,
    string? ReplyTo,
    string? CorrelationId,
    string? ConversationId,
    string? CausationId,
    int DeliveryCount,
    string? PartitionKey,
    bool Durable,
    int? Priority,
    string? TimeToLive,
    Dictionary<string, string>? Headers,
    bool? RawBody = null);
