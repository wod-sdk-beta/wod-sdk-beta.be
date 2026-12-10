using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>An event whose handler succeeds and records receipt.</summary>
public sealed record PingEvent : IEvent
{
    /// <summary>Gets the event's payload value.</summary>
    public required string Value { get; init; }
}
