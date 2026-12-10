using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>Handles test redrives by always throwing.</summary>
public sealed class RedrivePoisonHandler : IEventHandler<RedrivePoison>
{
    public ValueTask HandleAsync(EventContext<RedrivePoison> context, CancellationToken cancellationToken)
        => throw new InvalidOperationException("poison");
}
