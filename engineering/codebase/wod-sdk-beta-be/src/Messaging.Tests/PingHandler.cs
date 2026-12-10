using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>Handles ping events by recording them.</summary>
public sealed class PingHandler(EventCollector collector) : IEventHandler<PingEvent>
{
    public ValueTask HandleAsync(EventContext<PingEvent> context, CancellationToken cancellationToken)
    {
        collector.Record(context.Event);
        return ValueTask.CompletedTask;
    }
}
