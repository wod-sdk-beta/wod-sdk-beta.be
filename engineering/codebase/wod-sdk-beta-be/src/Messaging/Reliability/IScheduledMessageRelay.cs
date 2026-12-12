namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>Defines behavior that sends the scheduled messages that have come due. Driven by a periodic job, or called directly.</summary>
public interface IScheduledMessageRelay
{
    /// <summary>Send every due message, batch after batch, until none is due or the transport faults.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>How many rows were sent.</returns>
    ValueTask<int> RelayDueAsync(CancellationToken cancellationToken = default);
}
