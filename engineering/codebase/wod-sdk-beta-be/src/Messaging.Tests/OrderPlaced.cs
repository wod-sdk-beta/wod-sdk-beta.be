using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>Initiating event — correlates by order id.</summary>
public sealed record OrderPlaced : IEvent
{
    /// <summary>Gets the placed order's id.</summary>
    public required string OrderId { get; init; }

    /// <summary>Gets the placed order's total.</summary>
    public required decimal Total { get; init; }
}
