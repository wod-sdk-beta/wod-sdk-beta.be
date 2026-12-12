using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;

/// <summary>
/// The durable <see cref="IDeadLetterRepository"/> over <c>dead_letter_messages</c>: what the consume pipeline gave up on is written here before the broker is acknowledged, then browsed, redriven and purged from here.
/// Described in <c>Reliability/Ef/Ef.md</c>.
/// </summary>
/// <remarks>
///   - every member opens its own scope and context, so it never joins a handler's transaction
///   - a redrive sends first and deletes the row only if its <c>dead_lettered_at</c> still matches, so a fresh death of the same message is kept and a crash in between repeats the send under the same id
///   - a row that no longer decodes is returned with its payload as the body, browsable and purgeable but not redrivable
/// </remarks>
/// <typeparam name="TContext">The application's DbContext.</typeparam>
internal sealed partial class EfDeadLetterRepository<TContext>(
    IServiceScopeFactory scopes,
    StoredEnvelopeCodec codec,
    ISendTransport sendTransport,
    ReceiveEndpointResolver endpoints,
    ILogger<EfDeadLetterRepository<TContext>> logger) : IDurableDeadLetterRepository
    where TContext : DbContext
{
    private const string DeadLetteredState = "dead_lettered";
    private const string QuarantinedState = "quarantined";

    public async ValueTask DeadLetterAsync(DeadLetterRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var stored = codec.Encode(record.Envelope);
        try
        {
            await UpsertAsync(record, stored, cancellationToken);
        }
        catch (DbUpdateException) when (!cancellationToken.IsCancellationRequested)
        {
            // A concurrent first death of the same message inserted the key between the read and the write: the row exists now, so write over it.
            await UpsertAsync(record, stored, cancellationToken);
        }

        LogDeadLettered(record.MessageId, record.Destination, record.Reason);
    }

    public async IAsyncEnumerable<DeadLetterRecord> ReadAsync(string source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var rows = context.Set<DeadLetterMessageEntity>()
            .AsNoTracking()
            .Where(row => row.Source == source)
            .OrderByDescending(row => row.DeadLetteredAt)
            .AsAsyncEnumerable();

        await foreach (var row in rows.WithCancellation(cancellationToken))
            yield return ToRecord(row);
    }

    public async IAsyncEnumerable<DeadLetterRecord> QueryAsync(DeadLetterQuery query, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = query.Limit > 0 ? query.Limit : int.MaxValue;

        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        IQueryable<DeadLetterMessageEntity> rows = context.Set<DeadLetterMessageEntity>().AsNoTracking();

        // SQL narrows on what a column holds; the rest (exception type, reason, effective redrive count) is the query's own Matches, so the meaning equals the in-memory store's.
        if (query.Sources.Count > 0)
        {
            var sources = query.Sources.ToArray();
            rows = rows.Where(row => sources.Contains(row.Source));
        }

        if (query.DeadLetteredAfterUtc is { } after)
        {
            var from = after.ToUniversalTime();
            rows = rows.Where(row => row.DeadLetteredAt >= from);
        }

        if (query.DeadLetteredBeforeUtc is { } before)
        {
            var until = before.ToUniversalTime();
            rows = rows.Where(row => row.DeadLetteredAt < until);
        }

        if (query.QuarantinedOnly)
            rows = rows.Where(row => row.State == QuarantinedState);
        else if (!query.IncludeQuarantined)
            rows = rows.Where(row => row.State == DeadLetteredState);

        var returned = 0;
        await foreach (var row in rows.OrderByDescending(row => row.DeadLetteredAt).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            var record = ToRecord(row);
            if (!query.Matches(record))
                continue;

            yield return record;
            if (++returned >= limit)
                yield break;
        }
    }

    public async ValueTask<DeadLetterRecord?> FindAsync(string messageId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var row = await context.Set<DeadLetterMessageEntity>().AsNoTracking().FirstOrDefaultAsync(entity => entity.MessageId == messageId, cancellationToken);
        return row is null ? null : ToRecord(row);
    }

    public async ValueTask<bool> UpdateAsync(DeadLetterRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var state = StateText(record.State);
        var redriveCount = record.RedriveCount;
        var lastRedrivenAt = record.LastRedrivenAtUtc?.ToUniversalTime();

        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var rows = context.Set<DeadLetterMessageEntity>().Where(entity => entity.MessageId == record.MessageId);

        // The payload stays as stored. A record that stands in for a row that no longer decodes keeps its stored metadata too: its envelope is a placeholder, not the original.
        var affected = record.Envelope.BodyType == typeof(byte[])
            ? await rows.ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(entity => entity.State, state)
                    .SetProperty(entity => entity.RedriveCount, redriveCount)
                    .SetProperty(entity => entity.LastRedrivenAt, lastRedrivenAt),
                cancellationToken)
            : await UpdateWithMetadataAsync(rows, record, state, redriveCount, lastRedrivenAt, cancellationToken);
        return affected > 0;
    }

    public async ValueTask<bool> RemoveAsync(string messageId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var affected = await context.Set<DeadLetterMessageEntity>().Where(entity => entity.MessageId == messageId).ExecuteDeleteAsync(cancellationToken);
        if (affected > 0)
            LogPurged(messageId);

        return affected > 0;
    }

    public async ValueTask ReplayAsync(string messageId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var row = await context.Set<DeadLetterMessageEntity>().AsNoTracking().FirstOrDefaultAsync(entity => entity.MessageId == messageId, cancellationToken);
        if (row is null)
            return;

        var decoding = codec.Decode(ToStored(row));
        if (decoding.Envelope is not { } decoded)
        {
            var detail = decoding.UnknownType is { } token ? $"event type {token} is unknown to this process" : decoding.Error;
            throw new InvalidOperationException($"Dead letter {messageId} no longer decodes: {detail}");
        }

        // A fresh retry budget, addressed to the endpoint that gave it up (routed by type, so the endpoint's own key is added only where the topology binds it).
        var envelope = decoded with { DeliveryCount = 0, NotBeforeUtc = null };
        if (row.Endpoint is { } endpoint)
            envelope = endpoints.AddressTo(envelope with { Destination = envelope.BodyType.Name }, endpoint);

        await sendTransport.SendAsync(envelope, cancellationToken);

        // Only the death that was replayed: a newer death of the same message has a later instant and stays.
        var deadLetteredAt = row.DeadLetteredAt;
        await context.Set<DeadLetterMessageEntity>()
            .Where(entity => entity.MessageId == messageId && entity.DeadLetteredAt == deadLetteredAt)
            .ExecuteDeleteAsync(cancellationToken);
    }

    private async Task UpsertAsync(DeadLetterRecord record, StoredEnvelope stored, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        var rows = context.Set<DeadLetterMessageEntity>();
        var row = await rows.FirstOrDefaultAsync(entity => entity.MessageId == record.MessageId, cancellationToken);
        if (row is null)
        {
            row = new DeadLetterMessageEntity { MessageId = record.MessageId };
            rows.Add(row);
        }

        row.Source = record.Destination;
        row.Endpoint = record.Endpoint;
        row.Reason = record.Reason;
        row.ExceptionType = record.ExceptionType;
        row.Type = stored.Type;
        row.WireType = stored.WireType;
        row.ContentType = stored.ContentType;
        row.Payload = stored.Payload;
        row.EnvelopeJson = stored.EnvelopeJson;
        row.DeadLetteredAt = record.DeadLetteredAtUtc.ToUniversalTime();
        row.RedriveCount = record.RedriveCount;
        row.LastRedrivenAt = record.LastRedrivenAtUtc?.ToUniversalTime();
        row.State = StateText(record.State);
        await context.SaveChangesAsync(cancellationToken);
    }

    private async Task<int> UpdateWithMetadataAsync(
        IQueryable<DeadLetterMessageEntity> rows,
        DeadLetterRecord record,
        string state,
        int redriveCount,
        DateTimeOffset? lastRedrivenAt,
        CancellationToken cancellationToken)
    {
        var envelopeJson = codec.EncodeMetadata(record.Envelope);
        return await rows.ExecuteUpdateAsync(
            setters => setters
                .SetProperty(entity => entity.State, state)
                .SetProperty(entity => entity.RedriveCount, redriveCount)
                .SetProperty(entity => entity.LastRedrivenAt, lastRedrivenAt)
                .SetProperty(entity => entity.EnvelopeJson, envelopeJson),
            cancellationToken);
    }

    private DeadLetterRecord ToRecord(DeadLetterMessageEntity row)
    {
        var decoding = codec.Decode(ToStored(row));
        EventEnvelopeModel envelope;
        if (decoding.Envelope is { } decoded)
        {
            envelope = decoded;
        }
        else
        {
            LogUndecodable(row.MessageId, decoding.UnknownType is { } token ? $"event type {token} is unknown to this process" : decoding.Error ?? "unreadable");
            envelope = new EventEnvelopeModel { MessageId = row.MessageId, Body = row.Payload, BodyType = typeof(byte[]), Destination = row.Source };
        }

        return new DeadLetterRecord
        {
            MessageId = row.MessageId,
            Destination = row.Source,
            Reason = row.Reason,
            ExceptionType = row.ExceptionType,
            Envelope = envelope,
            DeadLetteredAtUtc = row.DeadLetteredAt,
            RedriveCount = row.RedriveCount,
            LastRedrivenAtUtc = row.LastRedrivenAt,
            State = string.Equals(row.State, QuarantinedState, StringComparison.Ordinal) ? DeadLetterState.Quarantined : DeadLetterState.DeadLettered,
            Endpoint = row.Endpoint,
        };
    }

    private static StoredEnvelope ToStored(DeadLetterMessageEntity row)
        => new(row.MessageId, row.Source, row.Type, row.WireType, row.ContentType, row.Payload, row.EnvelopeJson);

    private static string StateText(DeadLetterState state) => state == DeadLetterState.Quarantined ? QuarantinedState : DeadLetteredState;

    [LoggerMessage(EventId = 6087, Level = LogLevel.Error, Message = "Dead-lettered message {MessageId} from {Source} into the store: {Reason}")]
    private partial void LogDeadLettered(string messageId, string source, string reason);

    [LoggerMessage(EventId = 6088, Level = LogLevel.Warning, Message = "Dead-letter record {MessageId} no longer decodes ({Detail}); it can be browsed and purged, not redriven")]
    private partial void LogUndecodable(string messageId, string detail);

    [LoggerMessage(EventId = 6079, Level = LogLevel.Information, Message = "Purged dead-letter record {MessageId}")]
    private partial void LogPurged(string messageId);
}
