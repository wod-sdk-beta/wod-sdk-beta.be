using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Models;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>Schedules an envelope by storing it in <c>scheduled_messages</c>, where the relay sends it once due.</summary>
/// <remarks>The row is durable when <c>ScheduleAsync</c> returns, in its own scope and transaction, never the handler's.</remarks>
/// <typeparam name="TContext">The application's DbContext.</typeparam>
internal sealed class EfScheduledDeliveryService<TContext>(IServiceScopeFactory scopes, StoredEnvelopeCodec codec, TimeProvider timeProvider) : IDelayedDeliveryService
    where TContext : DbContext
{
    public async ValueTask ScheduleAsync(EventEnvelopeModel envelope, DateTimeOffset notBeforeUtc, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var stored = codec.Encode(envelope);
        var now = timeProvider.GetUtcNow();
        var due = notBeforeUtc.ToUniversalTime();

        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        context.Set<ScheduledMessageEntity>().Add(new ScheduledMessageEntity
        {
            Id = Guid.CreateVersion7(now),
            MessageId = stored.MessageId,
            Destination = stored.Destination,
            Type = stored.Type,
            WireType = stored.WireType,
            ContentType = stored.ContentType,
            Payload = stored.Payload,
            EnvelopeJson = stored.EnvelopeJson,
            DueAt = due,
            NextAttemptAt = due,
            Attempts = 0,
            ScheduledAt = now,
        });
        await context.SaveChangesAsync(cancellationToken);
    }
}
