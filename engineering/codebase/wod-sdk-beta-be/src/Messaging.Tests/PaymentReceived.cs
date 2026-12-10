using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>Advancing event — correlates by the same order id.</summary>
public sealed record PaymentReceived : IEvent
{
    /// <summary>Gets the paid order's id.</summary>
    public required string OrderId { get; init; }

    /// <summary>Gets the payment amount received.</summary>
    public required decimal Amount { get; init; }
}
