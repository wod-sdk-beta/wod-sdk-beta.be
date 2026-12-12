using WoD.Sdk.Beta.Be.Messaging.Models;

namespace WoD.Sdk.Beta.Be.Messaging.Transport;

/// <summary>
/// Names the consume endpoint a re-sent message is meant for, and tells whether this process consumes one. A retry is
/// addressed to the endpoint that failed, so another endpoint subscribed to the same type never sees it twice.
/// </summary>
/// <remarks>
///   - addressing alone fails where everything rides one topic or subject, or where endpoint-name keys are off
///   - the <see cref="MessageHeaderConstants.TargetEndpoint"/> header makes the guard hold on every broker and configuration
///   - without a topology (the in-memory transport) nothing is resolved or guarded
/// </remarks>
internal sealed class ReceiveEndpointResolver(ITopologyService? topology = null)
{
    /// <summary>Whether a topology is registered; without one (the in-memory transport) nothing is resolved or guarded.</summary>
    public bool HasTopology => topology is not null;

    /// <summary>The queue of the endpoint that consumes <c>envelope.BodyType</c> in this process; null without a topology or a match.</summary>
    /// <param name="envelope">The envelope to place.</param>
    public string? Resolve(EventEnvelopeModel envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (topology is null)
            return null;

        foreach (var endpoint in topology.ConsumeEndpoints)
            if (endpoint.MessageTypes.Contains(envelope.BodyType))
                return endpoint.Queue;

        return null;
    }

    /// <summary>True when <paramref name="endpoint"/> is the Queue of one of this process's ConsumeEndpoints (ordinal).</summary>
    /// <param name="endpoint">The endpoint name carried by a message.</param>
    public bool Consumes(string endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (topology is null)
            return false;

        foreach (var consumed in topology.ConsumeEndpoints)
            if (string.Equals(consumed.Queue, endpoint, StringComparison.Ordinal))
                return true;

        return false;
    }

    /// <summary>
    /// A copy stamped with <c>TargetEndpoint = endpoint</c>, and <c>Destination = endpoint</c> when the topology binds the endpoint's own key
    /// (<c>topology.BindsRoutingKey(topology.ResolveRoutingKey(envelope with { Destination = endpoint }))</c>); else Destination is kept.
    /// </summary>
    /// <param name="envelope">The envelope to re-send.</param>
    /// <param name="endpoint">The endpoint that failed.</param>
    public EventEnvelopeModel AddressTo(EventEnvelopeModel envelope, string endpoint)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        ArgumentException.ThrowIfNullOrEmpty(endpoint);

        var headers = new Dictionary<string, string>(envelope.Headers, StringComparer.Ordinal)
        {
            [MessageHeaderConstants.TargetEndpoint] = endpoint,
        };
        var addressed = envelope with { Headers = headers };
        if (topology is null)
            return addressed;

        var routingKey = topology.ResolveRoutingKey(addressed with { Destination = endpoint });
        return topology.BindsRoutingKey(routingKey) ? addressed with { Destination = endpoint } : addressed;
    }
}
