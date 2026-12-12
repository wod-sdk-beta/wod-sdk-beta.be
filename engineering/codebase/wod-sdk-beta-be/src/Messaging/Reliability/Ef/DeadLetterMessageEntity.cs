using WoD.Sdk.Beta.Be.Data.Abstractions;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Represents a message the consume pipeline gave up on, held in the dead-letter store until an operator redrives, quarantines or purges it.</summary>
public sealed class DeadLetterMessageEntity : IHasTableName
{
    /// <summary>The dead-letter table name.</summary>
    public static string TableName => "dead_letter_messages";

    /// <summary>The dead-lettered message id; the key, so a second death of one message is an update.</summary>
    public string MessageId { get; set; } = string.Empty;

    /// <summary>Where the message died: the consume endpoint, else the envelope's destination.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>The consume endpoint that gave the message up; a redrive is addressed to it alone. Null when the topology names none.</summary>
    public string? Endpoint { get; set; }

    /// <summary>Human-readable failure reason.</summary>
    public string Reason { get; set; } = string.Empty;

    /// <summary>Full name of the terminal exception type, if any.</summary>
    public string? ExceptionType { get; set; }

    /// <summary>The <c>IMessageTypeMapper</c> token of the envelope's body type.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>The token of the substituted wire type when a send-path transformation replaced the body; else null.</summary>
    public string? WireType { get; set; }

    /// <summary>Format of <see cref="Payload"/>: the serializer's content type.</summary>
    public string ContentType { get; set; } = string.Empty;

    /// <summary>The bytes that go back on the wire.</summary>
    public byte[] Payload { get; set; } = [];

    /// <summary>Every other envelope field, as camelCase JSON; its headers carry the <c>wod-dl-redrive-count</c> marker.</summary>
    public string EnvelopeJson { get; set; } = "{}";

    /// <summary>When the message was dead-lettered (UTC).</summary>
    public DateTimeOffset DeadLetteredAt { get; set; }

    /// <summary>How many times an operator has redriven the message.</summary>
    public int RedriveCount { get; set; }

    /// <summary>When the message was last redriven (UTC); null if it never was.</summary>
    public DateTimeOffset? LastRedrivenAt { get; set; }

    /// <summary>Administration state: <c>dead_lettered</c> or <c>quarantined</c>.</summary>
    public string State { get; set; } = "dead_lettered";
}
