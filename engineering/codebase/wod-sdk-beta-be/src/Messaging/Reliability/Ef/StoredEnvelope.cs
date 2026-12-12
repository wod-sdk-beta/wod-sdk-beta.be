using WoD.Sdk.Beta.Be.Messaging.Models;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>The columns an EF store keeps for one envelope.</summary>
/// <param name="MessageId">The envelope's message id.</param>
/// <param name="Destination">The envelope's destination.</param>
/// <param name="Type">The type token of the body type.</param>
/// <param name="WireType">The type token of the substituted wire type; null when the body is not substituted.</param>
/// <param name="ContentType">The serializer's content type.</param>
/// <param name="Payload">The wire bytes.</param>
/// <param name="EnvelopeJson">Every other envelope field, as camelCase JSON.</param>
internal readonly record struct StoredEnvelope(
    string MessageId,
    string Destination,
    string Type,
    string? WireType,
    string ContentType,
    byte[] Payload,
    string EnvelopeJson);

/// <summary>What a stored envelope decoded to: the envelope, or the unknown type token, or the reason it never will.</summary>
/// <param name="Envelope">The decoded envelope; null on a failure.</param>
/// <param name="UnknownType">The type token this replica does not resolve, which a newer replica may.</param>
/// <param name="Error">Why the row can never decode on any replica.</param>
internal sealed record StoredEnvelopeDecoding(EventEnvelopeModel? Envelope, string? UnknownType, string? Error);
