using System.Text.Json;
using System.Xml;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Serialization;
using WoD.Sdk.Beta.Be.Messaging.Serialization.Serializers;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Turns an envelope into the columns an EF store keeps, and back, keeping the wire bytes exact.</summary>
/// <remarks>
/// A decoded envelope whose <c>RawBody</c> was set carries its stored bytes in <c>RawBody</c> again, with the wire type it had (null for a transparent transformation such as compression);
/// no adapter reads <c>Body</c> then, so a raw body with no wire type keeps its bytes as <c>Body</c> rather than decoding bytes the serializer may not read.
/// </remarks>
internal sealed class StoredEnvelopeCodec(IMessageSerializer serializer, IMessageTypeMapper typeMapper)
{
    /// <summary>Encode an envelope. <c>NotBeforeUtc</c> is never stored: the store's own due column owns the time.</summary>
    /// <param name="envelope">The envelope.</param>
    public StoredEnvelope Encode(EventEnvelopeModel envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new StoredEnvelope(
            envelope.MessageId,
            envelope.Destination,
            typeMapper.ToTypeToken(envelope.BodyType),
            envelope.RawBodyType is { } wire ? typeMapper.ToTypeToken(wire) : null,
            serializer.ContentType,
            envelope.ToWireBody(serializer),
            EncodeMetadata(envelope));
    }

    /// <summary>Encode only the fields no column holds, for a store that rewrites a row's metadata and leaves its payload as stored.</summary>
    /// <param name="envelope">The envelope.</param>
    public string EncodeMetadata(EventEnvelopeModel envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var metadata = new StoredEnvelopeMetadata(
            envelope.OccurredOnUtc,
            envelope.ReplyTo,
            envelope.CorrelationId,
            envelope.ConversationId,
            envelope.CausationId,
            envelope.DeliveryCount,
            envelope.PartitionKey,
            envelope.Durable,
            envelope.Priority,
            envelope.TimeToLive is { } ttl ? XmlConvert.ToString(ttl) : null,
            envelope.Headers.Count == 0 ? null : new Dictionary<string, string>(envelope.Headers, StringComparer.Ordinal),
            envelope.RawBody is null ? null : true);
        return JsonSerializer.Serialize(metadata, StoredEnvelopeJsonContext.Default.StoredEnvelopeMetadata);
    }

    /// <summary>Decode stored columns into an envelope, an unknown type token, or an error.</summary>
    /// <param name="stored">The stored columns.</param>
    public StoredEnvelopeDecoding Decode(StoredEnvelope stored)
    {
        if (!string.Equals(stored.ContentType, serializer.ContentType, StringComparison.OrdinalIgnoreCase))
            return Fail($"Payload content type '{stored.ContentType}' does not match the registered serializer '{serializer.ContentType}'.");

        var bodyType = typeMapper.ResolveType(stored.Type);
        if (bodyType is null)
            return new StoredEnvelopeDecoding(null, stored.Type, null);

        Type? wireType = null;
        if (!string.IsNullOrEmpty(stored.WireType))
        {
            wireType = typeMapper.ResolveType(stored.WireType);
            if (wireType is null)
                return new StoredEnvelopeDecoding(null, stored.WireType, null);
        }

        StoredEnvelopeMetadata? metadata;
        TimeSpan? timeToLive;
        try
        {
            metadata = JsonSerializer.Deserialize(stored.EnvelopeJson, StoredEnvelopeJsonContext.Default.StoredEnvelopeMetadata);
            timeToLive = metadata?.TimeToLive is { } text ? XmlConvert.ToTimeSpan(text) : null;
        }
        catch (Exception ex) when (ex is JsonException or FormatException or OverflowException)
        {
            return Fail(ex.Message);
        }

        if (metadata is null)
            return Fail("The stored envelope metadata is empty.");

        var hasRawBody = metadata.RawBody ?? (wireType is not null); // a row written before the flag has a raw body exactly when it has a wire type
        object body = stored.Payload;
        if (!hasRawBody || wireType is not null)
        {
            if (serializer.Deserialize(stored.Payload, wireType ?? bodyType).IsFailure(out var decodeError, out var decoded))
                return Fail(decodeError.Message);

            body = decoded;
        }

        var envelope = new EventEnvelopeModel
        {
            MessageId = stored.MessageId,
            OccurredOnUtc = metadata.OccurredOn,
            Body = body,
            BodyType = bodyType,
            ContentType = serializer.ContentType,
            Destination = stored.Destination,
            ReplyTo = metadata.ReplyTo,
            CorrelationId = metadata.CorrelationId,
            ConversationId = metadata.ConversationId,
            CausationId = metadata.CausationId,
            DeliveryCount = metadata.DeliveryCount,
            NotBeforeUtc = null,
            PartitionKey = metadata.PartitionKey,
            Durable = metadata.Durable,
            Priority = metadata.Priority,
            TimeToLive = timeToLive,
            Headers = metadata.Headers ?? new Dictionary<string, string>(),
            RawBody = hasRawBody ? new ReadOnlyMemory<byte>(stored.Payload) : (ReadOnlyMemory<byte>?)null, // a bare null would convert through byte[] to an empty buffer
            RawBodyType = wireType,
        };
        return new StoredEnvelopeDecoding(envelope, null, null);
    }

    private static StoredEnvelopeDecoding Fail(string error) => new(null, null, error);
}
