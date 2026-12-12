using WoD.Sdk.Beta.Be.Messaging.Buses;

namespace WoD.Sdk.Beta.Be.Messaging.Saga;

/// <summary>
/// Default timeout scheduler. A timeout is an ordinary event: it is published by type, never sent to an ad-hoc
/// destination, so it lands on the routing key the saga's own handler already binds — the one addressing shape that is
/// guaranteed routable under the B4 topology.
/// </summary>
/// <remarks>
///   - published through the bus with <see cref="PublishOptions.Delay"/>; the bus picks the transport's own delay or the registered scheduler
///   - delivery is at-least-once, and the stale-token check drops a duplicate
///   - a host that declares timeouts with neither is refused at start
///   - the correlation id doubles as <see cref="Models.EventEnvelopeModel.PartitionKey"/>, so a timeout cannot race the transition that scheduled it
/// </remarks>
internal sealed class SagaTimeoutService(IEventBus bus) : ISagaTimeoutService
{
    public ValueTask ScheduleAsync(SagaTimeoutRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return request.Publish(
            bus,
            new PublishOptions
            {
                CorrelationId = request.CorrelationId,
                PartitionKey = request.CorrelationId,
                Delay = request.Delay,
                Headers = BuildHeaders(request),
            },
            cancellationToken);
    }

    private static Dictionary<string, string> BuildHeaders(SagaTimeoutRequest request)
        => new(StringComparer.Ordinal)
        {
            [SagaHeaderConstants.TimeoutName] = request.Name,
            [SagaHeaderConstants.TimeoutToken] = request.Token,
        };
}
