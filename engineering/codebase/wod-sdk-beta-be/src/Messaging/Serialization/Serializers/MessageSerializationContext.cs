namespace WoD.Sdk.Beta.Be.Messaging.Serialization.Serializers;

/// <summary>Holds the identity an envelope fixed when it was created, for a wire format that carries it in the body.</summary>
/// <param name="MessageId">The envelope's <c>MessageId</c> — the same on every serialization of the event.</param>
/// <param name="OccurredOnUtc">The envelope's <c>OccurredOnUtc</c> — when the event was created, not when it was serialized.</param>
public readonly record struct MessageSerializationContext(string MessageId, DateTimeOffset OccurredOnUtc);
