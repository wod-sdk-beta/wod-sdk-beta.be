using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>Schedules through a transport that holds a message until an absolute instant (NativeScheduling): the envelope is sent now with NotBeforeUtc set.</summary>
internal sealed class TransportScheduledDeliveryService(ISendTransport sendTransport) : IDelayedDeliveryService
{
    /// <inheritdoc />
    public ValueTask ScheduleAsync(EventEnvelopeModel envelope, DateTimeOffset notBeforeUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return sendTransport.SendAsync(envelope with { NotBeforeUtc = notBeforeUtc }, cancellationToken);
    }
}
