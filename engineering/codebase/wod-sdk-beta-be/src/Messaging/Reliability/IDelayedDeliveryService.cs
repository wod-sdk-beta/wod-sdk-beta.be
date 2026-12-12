using WoD.Sdk.Beta.Be.Messaging.Models;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>Defines behavior that schedules an envelope for delayed (future) delivery.</summary>
/// <remarks>
///   - carries delayed retry too (<see cref="DelayedRetryOptions"/>) — a dropped envelope drops the retry
///   - only a durable implementation keeps re-enqueued retries across a restart
///   - one route for every delay: the bus hands a delayed publish or a saga timeout here when its transport cannot delay (no <c>NativeDelay</c>/<c>NativeScheduling</c>)
///   - a delayed publish with none registered throws <see cref="NotSupportedException"/> before anything is sent
///   - the host refuses to start when a delay feature is enabled and nothing can serve it
/// </remarks>
public interface IDelayedDeliveryService
{
    /// <summary>Schedule an envelope to become deliverable at or after <paramref name="notBeforeUtc"/>.</summary>
    /// <param name="envelope">The envelope to schedule.</param>
    /// <param name="notBeforeUtc">Earliest delivery time (UTC).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    ValueTask ScheduleAsync(EventEnvelopeModel envelope, DateTimeOffset notBeforeUtc, CancellationToken cancellationToken);
}
