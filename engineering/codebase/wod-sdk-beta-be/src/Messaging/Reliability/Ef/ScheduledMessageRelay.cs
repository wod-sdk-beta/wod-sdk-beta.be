using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>
/// Sends due <see cref="ScheduledMessageEntity"/> rows to the transport: claim a batch, decode each row, send its envelope, then delete the row
/// in the claim's transaction. A send fault backs the row off and stops the batch; an unknown type backs it off and the batch goes on; either parks
/// the row only at <see cref="ScheduledDeliveryOptions.MaxRelayAttempts"/> once it is also older than <see cref="ScheduledDeliveryOptions.MinAgeBeforePark"/>;
/// an undecodable row is parked at once. Described in <c>Reliability/Ef/Ef.md</c>.
/// </summary>
/// <typeparam name="TContext">The application's DbContext.</typeparam>
internal sealed partial class ScheduledMessageRelay<TContext>(
    TContext context,
    ISendTransport sendTransport,
    StoredEnvelopeCodec codec,
    TimeProvider timeProvider,
    ScheduledDeliveryOptions options,
    ILogger<ScheduledMessageRelay<TContext>> logger) : IScheduledMessageRelay
    where TContext : DbContext
{
    public async ValueTask<int> RelayDueAsync(CancellationToken cancellationToken = default)
    {
        // The claim opens its own transaction, so under a retrying execution strategy claim, send and delete run as one retryable unit.
        var strategy = context.Database.CreateExecutionStrategy();
        var total = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var (claimed, sent, stopped) = await strategy.ExecuteAsync(RelayBatchAsync, cancellationToken);
            total += sent;
            if (claimed < options.BatchSize || stopped)
                break;
        }

        return total;
    }

    private async Task<(int Claimed, int Sent, bool Stopped)> RelayBatchAsync(CancellationToken cancellationToken)
    {
        context.ChangeTracker.Clear(); // a retried unit starts from what the database holds
        await using var claim = await ClaimDueAsync(timeProvider.GetUtcNow(), cancellationToken);

        var sent = 0;
        var stopped = false;
        foreach (var row in claim.Rows)
        {
            // Stop between rows on shutdown; the rows already sent are settled below, so none is sent twice.
            if (cancellationToken.IsCancellationRequested)
                break;

            var decoding = codec.Decode(new StoredEnvelope(row.MessageId, row.Destination, row.Type, row.WireType, row.ContentType, row.Payload, row.EnvelopeJson));
            if (decoding.UnknownType is { } unknown)
            {
                // A newer replica may know the type during a rolling deploy: cost an attempt, keep the batch going.
                Retry(row, $"Unresolved event type '{unknown}'.");
                LogTypeUnresolved(row.MessageId, unknown, row.Attempts, options.MaxRelayAttempts);
                continue;
            }

            if (decoding.Envelope is not { } envelope)
            {
                Park(row, decoding.Error ?? "The stored envelope did not decode.");
                continue;
            }

            try
            {
                // Re-root the send in the producer's trace; the staged traceparent also travels as a header.
                using (OutboxDispatchHeaderMapper.StartTraceContinuation(envelope.Headers))
                {
                    await sendTransport.SendAsync(envelope, cancellationToken);
                }

                context.Remove(row);
                sent++;
                LogRelayed(row.MessageId, row.Destination, row.DueAt);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A transport fault: back this row off and leave the rest of the batch untouched; they would fail the same way.
                Retry(row, ex.Message);
                if (row.ParkedAt is null)
                    LogRelayFailed(ex, row.MessageId, row.Attempts, row.NextAttemptAt);

                stopped = true;
                break;
            }
        }

        // Settle on a token shutdown does not cancel, bounded by the settle timeout: a sent row must keep its delete.
        using var settle = new CancellationTokenSource(options.SettleTimeout, timeProvider);
        if (claim.Rows.Count > 0)
            await context.SaveChangesAsync(settle.Token);

        await claim.CommitAsync(settle.Token);
        return (claim.Rows.Count, sent, stopped);
    }

    // PostgreSQL claims with SKIP LOCKED inside a transaction; any other provider polls unlocked (single relay).
    private async Task<RowClaim<ScheduledMessageEntity>> ClaimDueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (!context.Database.IsNpgsql())
        {
            var due = await context.Set<ScheduledMessageEntity>()
                .Where(row => row.ParkedAt == null && row.NextAttemptAt <= now)
                .OrderBy(row => row.NextAttemptAt)
                .Take(options.BatchSize)
                .ToListAsync(cancellationToken);
            return new RowClaim<ScheduledMessageEntity>(due);
        }

        // {0} is the claim time and {1} the batch size; identifiers are quoted from the model, never written as literals.
        var next = PostgresModelSql.Column<ScheduledMessageEntity>(context, nameof(ScheduledMessageEntity.NextAttemptAt));
        var sql = $"SELECT * FROM {PostgresModelSql.Table<ScheduledMessageEntity>(context)} " +
                  $"WHERE {PostgresModelSql.Column<ScheduledMessageEntity>(context, nameof(ScheduledMessageEntity.ParkedAt))} IS NULL AND {next} <= {{0}} " +
                  $"ORDER BY {next} FOR UPDATE SKIP LOCKED LIMIT {{1}}";
        var transaction = await context.Database.BeginTransactionAsync(cancellationToken);

        List<ScheduledMessageEntity> claimed;
        try
        {
            // Call the relational extension explicitly: the mono-lib also references EF Cosmos, which declares a rival FromSqlRaw.
            claimed = await RelationalQueryableExtensions
                .FromSqlRaw(context.Set<ScheduledMessageEntity>(), sql, now, options.BatchSize)
                .ToListAsync(cancellationToken);
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }

        if (claimed.Count == 0)
        {
            await transaction.DisposeAsync(); // nothing claimed: release the read-only transaction now
            return new RowClaim<ScheduledMessageEntity>(claimed);
        }

        return new RowClaim<ScheduledMessageEntity>(claimed, transaction);
    }

    // Bump attempts and back the row off exponentially; park it only once it is at the attempt cap AND older than MinAgeBeforePark, counted from due_at.
    private void Retry(ScheduledMessageEntity row, string error)
    {
        var now = timeProvider.GetUtcNow();
        if (row.Attempts + 1 >= options.MaxRelayAttempts && now - row.DueAt >= options.MinAgeBeforePark)
        {
            Park(row, error);
            return;
        }

        row.Attempts++;
        row.Error = error;
        row.NextAttemptAt = now + OutboxBackoff.Delay(row.Attempts, options.RetryBaseDelay, options.RetryMaxDelay, Random.Shared.NextDouble());
    }

    // Stop a row that cannot succeed: keep it with its error until an operator re-arms it.
    private void Park(ScheduledMessageEntity row, string error)
    {
        row.Attempts++;
        row.Error = error;
        row.ParkedAt = timeProvider.GetUtcNow();
        LogParked(row.MessageId, error);
    }

    [LoggerMessage(EventId = 6210, Level = LogLevel.Debug, Message = "Relayed scheduled message {MessageId} to {Destination}, due {DueAt}")]
    private partial void LogRelayed(string messageId, string destination, DateTimeOffset dueAt);

    [LoggerMessage(EventId = 6211, Level = LogLevel.Warning, Message = "Relaying scheduled message {MessageId} failed (attempt {Attempts}); next attempt at {NextAttemptAt}")]
    private partial void LogRelayFailed(Exception exception, string messageId, int attempts, DateTimeOffset nextAttemptAt);

    [LoggerMessage(EventId = 6212, Level = LogLevel.Warning, Message = "Scheduled message {MessageId} has event type {Type} that this replica does not know (attempt {Attempts} of {MaxAttempts})")]
    private partial void LogTypeUnresolved(string messageId, string type, int attempts, int maxAttempts);

    [LoggerMessage(EventId = 6213, Level = LogLevel.Error, Message = "Parked scheduled message {MessageId}: {Error}")]
    private partial void LogParked(string messageId, string error);
}
