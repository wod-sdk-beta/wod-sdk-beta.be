using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>The saga's own scheduled timeout — correlates by the envelope's correlation id.</summary>
public sealed record PaymentOverdue : IEvent
{
    /// <summary>Gets the overdue order's id.</summary>
    public required string OrderId { get; init; }
}
