using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Messaging.Transport;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>The response contract for <see cref="PriceRequested"/>.</summary>
public sealed record PriceQuoted : IEvent
{
    /// <summary>Gets the quoted order's id.</summary>
    public required string OrderId { get; init; }

    /// <summary>Gets the quoted amount.</summary>
    public required decimal Amount { get; init; }
}
