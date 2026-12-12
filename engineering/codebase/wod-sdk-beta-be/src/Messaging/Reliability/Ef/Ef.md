# Messaging.Reliability.Ef

EF-backed **transactional outbox** — stage an event in the same DB transaction as the business write, so the two
commit atomically (no dual-write, no distributed transaction). A dispatcher (NEXT) drains pending rows to the `IEventBus`.

> No `IHasDomainEvents` / entity-event-scanning: events are staged **explicitly** via `IOutbox.EnqueueAsync`. Plain
> events, no marker on aggregates.

## Wire-up

```csharp
// 1. map the outbox + inbox entities (bespoke migrator owns the DDL; EF just maps over it)
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    base.OnModelCreating(modelBuilder);
    modelBuilder.ApplyOutboxModel();          // → outbox_messages
    modelBuilder.ApplyInboxModel();           // → inbox_messages
    modelBuilder.ApplyScheduledMessageModel(); // → scheduled_messages (only with AddEfScheduledDelivery)
}

// 2. register
builder.Services.AddEfOutbox<AppDbContext>();               // IOutbox (staging)
builder.Services.AddEfOutboxDispatcher<AppDbContext>(o => o.PollInterval = TimeSpan.FromSeconds(5));
                                                            // the claim is FOR UPDATE SKIP LOCKED on Postgres by default — see Multi-instance dispatch below
builder.Services.AddEfInbox<AppDbContext>(o => o.Retention = TimeSpan.FromDays(14));  // atomic inbox dedupe + effect + age pruning
builder.Services.AddEfScheduledDelivery<AppDbContext>();    // durable IDelayedDeliveryService + its relay — see Scheduled delivery below

// 3. stage inside a command (commits atomically with the entity write)
await _outbox.EnqueueAsync(
    new OutboxRecord(Guid.NewGuid().ToString(), typeof(OrderPlaced).FullName!, payloadBytes, now, headers), ct);
await _db.SaveChangesAsync(ct);               // order row + outbox row commit together
// → OutboxDispatcher polls, resolves `type` via IMessageTypeMapper, deserializes `payload` via IMessageSerializer,
//   publishes to IEventBus, stamps processed_on_utc.
```

Staging records the registered serializer's content type on the row (`content_type`), the same way a transport stamps it
on the wire envelope; dispatch fails a row loudly if that format no longer matches the registered `IMessageSerializer`
rather than deserializing it to garbage. `type` is whatever token the caller passes — `typeof(T).FullName!` above.
Resolution goes through `IMessageTypeMapper`, so a registered stable token or alias resolves; an unresolvable one costs an attempt and backs
off like a failed publish, so a replica of an older version leaves a newer replica's row for it; the row is **parked** only at the attempt
limit (error retained, see Retry, backoff and redrive) instead of being dropped.

## Headers on dispatch (`headers_json`)

The record's `Headers` are staged to `headers_json` and rebuilt into `PublishOptions` at dispatch — the outbox hop is
header-transparent. Reserved (`wod-`) control headers are **lifted onto their typed field** rather than passed through
raw, because every adapter drops caller-supplied reserved keys when writing wire headers and re-stamps its own from the
envelope:

| Staged header | Dispatched as |
|---|---|
| `wod-message-id` | `PublishOptions.MessageId` — else the row `id`, so a redelivery after a crash reuses the id the consumer's inbox dedupes on |
| `wod-reply-to` | `PublishOptions.ReplyTo` |
| `wod-conversation-id` | `PublishOptions.ConversationId` |
| `wod-partition-key` | `PublishOptions.PartitionKey` |
| `wod-event-type` · `wod-content-type` · `wod-dl-*` | dropped — the row's `type` / `content_type` columns own the first two, death headers describe a past dead-letter |
| everything else (`traceparent`, `tracestate`, app metadata) | `PublishOptions.Headers`, verbatim |

**W3C trace context survives the hop.** The bus stamps `traceparent` from the ambient `Activity`, which inside the
dispatcher's background loop is the dispatcher's — not the producer's. So dispatch first starts an `outbox dispatch`
activity parented to the row's staged `traceparent`/`tracestate`, and the publish it wraps lands in the producer's trace
instead of starting an orphan one. With no `ActivitySource` listener the staged header simply passes through untouched
and carries the trace by itself.

A caller id that is not a `Guid` cannot be the row's `Guid` primary key; staging carries it through `wod-message-id` so
it is not lost to the generated one. Malformed `headers_json` parks the row loudly (error retained, `Attempts` bumped)
rather than dispatching it without its headers.

## Migration (author for the bespoke migrator — `Migrations/NNN-add-outbox/`)

`Apply.sql`:

```sql
CREATE TABLE outbox_messages (
    id               uuid         NOT NULL,
    type             varchar(500) NOT NULL,
    payload          bytea        NOT NULL,
    content_type     varchar(100) NOT NULL DEFAULT 'application/json',
    occurred_on_utc  timestamptz  NOT NULL,
    headers_json     text         NOT NULL DEFAULT '{}',
    processed_on_utc timestamptz  NULL,
    attempts         int          NOT NULL DEFAULT 0,
    next_attempt_on_utc timestamptz NULL,          -- backoff: when a failed row is next due; NULL = due now
    error            text         NULL,
    CONSTRAINT pk_outbox_messages PRIMARY KEY (id)
);
CREATE INDEX ix_outbox_messages_pending ON outbox_messages (occurred_on_utc) WHERE processed_on_utc IS NULL;

CREATE TABLE inbox_messages (                      -- IInboxProcessor atomic dedupe + effect
    message_id  varchar(200) NOT NULL,
    seen_at_utc timestamptz  NOT NULL DEFAULT now(),
    CONSTRAINT pk_inbox_messages PRIMARY KEY (message_id)
);
CREATE INDEX ix_inbox_messages_seen_at ON inbox_messages (seen_at_utc);   -- the retention pruning scans by age
```

`Rollback.sql`:

```sql
DROP TABLE IF EXISTS inbox_messages;
DROP TABLE IF EXISTS outbox_messages;
```

### Already have an `outbox_messages` table? Add `content_type`

`content_type` is newer than the original DDL above. Existing deployments need a follow-up migration — every pre-existing
row was staged by the System.Text.Json serializer, so backfill it as such:

```sql
ALTER TABLE outbox_messages ADD COLUMN content_type varchar(100) NOT NULL DEFAULT 'application/json';
```

Without it the dispatcher's `SELECT *` claim (and the EF materializer) fails on the missing column. Leaving the column
empty rather than backfilling is also valid — dispatch then skips the format check for those rows.

### Already have the tables? Add `next_attempt_on_utc` and the inbox age index

`next_attempt_on_utc` carries the dispatcher's per-row backoff and is newer than the DDL above. Existing deployments need a follow-up
migration (`NULL` means due now, so existing pending rows are unaffected); the index serves the inbox pruning job:

```sql
ALTER TABLE outbox_messages ADD COLUMN next_attempt_on_utc timestamptz NULL;
CREATE INDEX ix_inbox_messages_seen_at ON inbox_messages (seen_at_utc);
```

Without the column the claim and the EF materializer fail on it, and so does staging: the EF materializer and the insert both name every mapped column, so `IOutbox` fails inside the application's own write transaction (the business change is rolled back with it), not only the dispatcher's claim. Add the column before deploying a version that maps it. Rollback: `DROP INDEX ix_inbox_messages_seen_at; ALTER TABLE outbox_messages DROP COLUMN next_attempt_on_utc;`.

## Types

| Type | Role |
|---|---|
| `OutboxMessageEntity` · `ApplyOutboxModel()` | maps `outbox_messages` |
| `EfOutbox<TContext>` · `AddEfOutbox<TContext>()` | `IOutbox` — adds the row to `TContext` (atomic staging) |
| `OutboxDispatcher<TContext>` · `AddEfOutboxDispatcher<TContext>(…)` | claims a batch (`IOutboxClaimRepository`) → resolves `type` (`IMessageTypeMapper`) → deserializes `payload` (`IMessageSerializer`) → rebuilds `PublishOptions` from `headers_json` (`OutboxDispatchHeaders`) → typed-publish to `IEventBus` → stamps `processed_on_utc`; polling hosted service |
| `IOutboxClaimRepository` · `IOutboxClaim` · `UnlockedOutboxClaimRepository` · `PostgresSkipLockedOutboxClaimRepository` | due-row claim seam — returns a claim handle (rows + the lock); the default picks `FOR UPDATE SKIP LOCKED` on Npgsql and an unlocked poll elsewhere |
| `InboxMessageEntity` · `ApplyInboxModel()` · `EfInboxProcessor<TContext>` · `AddEfInbox<TContext>()` · `EfInboxOptions` · `IInboxPruner` | `IInboxProcessor` — inbox row + handler effect in one transaction (inside the context's execution strategy); transport delivery remains at-least-once; a periodic job prunes rows past the retention |
| `IOutboxRedrive` | sends parked outbox rows again |
| `ScheduledMessageEntity` · `ApplyScheduledMessageModel()` · `EfScheduledDeliveryService<TContext>` · `ScheduledMessageRelay<TContext>` · `AddEfScheduledDelivery<TContext>()` · `ScheduledDeliveryOptions` · `IScheduledMessageRelay` | the scheduled-message store: `IDelayedDeliveryService` writes a row, a periodic job relays due rows to `ISendTransport` |

## Multi-instance dispatch (scale-out)

`AddEfOutboxDispatcher<TContext>()` registers a claim that follows the context's provider: **Postgres claims with `SELECT … FOR UPDATE SKIP LOCKED`**, any other provider polls oldest-first without locking (single-instance safe). Register your own `IOutboxClaimRepository` (or `UnlockedOutboxClaimRepository`) to choose differently.

The locking claim reads the schema, table and column names from the context's EF model (`GetSchema`, `GetTableName`, `GetColumnName`), so any naming convention or schema works — no literal `outbox_messages`. It selects only **due** rows (`processed_on_utc IS NULL AND (next_attempt_on_utc IS NULL OR next_attempt_on_utc <= now)`), oldest first, and holds the row locks in a transaction until the dispatcher saves its row changes and commits the returned `IOutboxClaim`. Concurrent dispatchers skip each other's locked rows, so every pending row is claimed by exactly one instance. The claim opens a transaction, so the dispatcher runs claim, publish and save as one unit inside `Database.CreateExecutionStrategy()`: it works with the SDK's `UseNpgsqlConventional` (retry on failure). A retried unit can publish a row again; the row id is the message id, so the consumer's inbox dedupes it. Covered by `Messaging.Tests/OutboxDispatcherTests.cs` and `OutboxSkipLockedTests.cs`.

Successfully processed rows are pruned after the retention window. Parked rows (below) retain their error and are not pruned, preserving operator evidence.

## Scheduled delivery (`scheduled_messages`)

`AddEfScheduledDelivery<TContext>()` gives every transport a durable `IDelayedDeliveryService`: a delayed publish, a delayed or second-level retry and a saga timeout are stored as rows and sent when due, so they survive a restart and work on RabbitMQ, Kafka, NATS and Redis Streams, which cannot hold a message. It replaces the transport's own scheduler (`Replace`, so call order does not matter) and registers the relay and a periodic job `scheduled-delivery-relay:{TContext}`. A second call for the same context changes nothing; the first call's options win. It has its own table rather than rows in `outbox_messages`: the outbox publishes by type through `IEventBus` (a fresh delivery count, no reserved headers, no endpoint address) and parks by the age of `occurred_on_utc`, which is wrong for a row due days later.

Migration (author `Migrations/NNN-add-scheduled-messages/Apply.sql`):

```sql
CREATE TABLE IF NOT EXISTS scheduled_messages (                -- IDelayedDeliveryService rows, relayed when due
    id              uuid         NOT NULL,                     -- Guid.CreateVersion7(), made by the SDK
    message_id      varchar(200) NOT NULL,                     -- the envelope's MessageId, kept across the hop
    destination     varchar(400) NOT NULL,                     -- the envelope's Destination: an endpoint or a type route
    type            varchar(500) NOT NULL,                     -- IMessageTypeMapper token of BodyType
    wire_type       varchar(500) NULL,                         -- token of RawBodyType when a transformation substituted the body
    content_type    varchar(100) NOT NULL,
    payload         bytea        NOT NULL,                     -- EventEnvelopeModel.ToWireBody
    envelope_json   text         NOT NULL,                     -- every other envelope field, camelCase
    due_at          timestamptz  NOT NULL,                     -- the requested instant; the park age counts from it
    next_attempt_at timestamptz  NOT NULL,                     -- due_at, then moved by backoff after a failed relay
    attempts        int          NOT NULL,
    error           text         NULL,
    parked_at       timestamptz  NULL,                         -- set when the relay gave up; re-arm with the UPDATE below
    scheduled_at    timestamptz  NOT NULL,
    CONSTRAINT pk_scheduled_messages PRIMARY KEY (id)
);
CREATE INDEX IF NOT EXISTS ix_scheduled_messages_next_attempt_at ON scheduled_messages (next_attempt_at) WHERE parked_at IS NULL;
```

`Rollback.sql`: `DROP TABLE IF EXISTS scheduled_messages;`. Re-arm parked rows: `UPDATE scheduled_messages SET parked_at = NULL, error = NULL, attempts = 0, next_attempt_at = now() WHERE parked_at IS NOT NULL;`. The application adds the table before it calls `AddEfScheduledDelivery`.

- **Stored envelope** — `payload` holds the wire bytes (`RawBody` when a claim check or compression pre-serialized them, else the serializer's output), so a claim-checked or compressed body goes back on the wire byte for byte; `type`/`wire_type` hold the `IMessageTypeMapper` tokens (`wire_type` is null for a compressed body, whose bytes still decode as `type` once decompressed); `envelope_json` holds the rest (times, ids, `deliveryCount`, `partitionKey`, `timeToLive` as an ISO-8601 duration, headers) and `rawBody: true` when the envelope carried a `RawBody`, so the relay sends `RawBody` again, with the `RawBodyType` it had (null for compression), and does not try to decode bytes the serializer may not read back. A row written without the flag counts as raw exactly when `wire_type` is set. `NotBeforeUtc` is never stored: `due_at` owns it. The relay sends the stored form straight to `ISendTransport` with `NotBeforeUtc = null`, not through `IEventBus`, so the message keeps its `MessageId`, delivery count and address and publish observers do not run twice.
- **Claim** — Postgres claims `WHERE parked_at IS NULL AND next_attempt_at <= now ORDER BY next_attempt_at FOR UPDATE SKIP LOCKED LIMIT BatchSize` in a transaction (names read from the EF model, like the outbox claim), so each due row goes to one replica; other providers poll unlocked and are **single-relay only**. `RelayDueAsync` drains batch after batch inside the context's execution strategy; the row is deleted in the claim's transaction once sent, so a crash between send and commit sends it again under the same `MessageId` and the consumer's inbox dedupes it. Nothing to prune.
- **Failures** — a send fault backs the row off (`min(RetryMaxDelay, RetryBaseDelay × 2^(attempts−1))` × jitter in [0.5, 1)) and stops the batch (log 6211); an unknown type token backs the row off and the batch goes on (6212), since a newer replica may know it; either parks only when `attempts >= MaxRelayAttempts` **and** `now - due_at >= MinAgeBeforePark` (24 h). An undecodable row (content type differs from the serializer, malformed `envelope_json`, a payload that does not decode) is parked at once. A parked row keeps `parked_at` and `error` and is never claimed (6213); there is no redrive API, the re-arm above is the tool.
- **Lateness** — a row is sent at most about `PollInterval` (1 s) after it is due. The transport's `NativeScheduling` does not matter here; a transport that delays natively keeps its own scheduler unless this store is registered.
- **One service per table** — like the outbox, the store assumes one service reads each table.
- **In-memory** — the store also works on the in-memory transport: its send path hands a future envelope to the scheduler, which is now the store.

## Dead letters (`dead_letter_messages`)

The durable dead-letter store: what the consume pipeline gave up on is written here on every transport, then browsed, redriven to the failing endpoint, quarantined and purged through `IDeadLetterAdmin`.
Wire-up: call `modelBuilder.ApplyDeadLetterModel();` in `OnModelCreating`, add the migration below, then `services.AddEfDeadLetterStore<AppDbContext>();` beside `AddDeadLetterAdmin()`.
`AddEfDeadLetterStore` registers `EfDeadLetterRepository<TContext>` as the `IDeadLetterRepository` (a marked `IDurableDeadLetterRepository`); a second call for one context does nothing, and a later `AddInMemoryDeadLetterQueryStore()` replaces it (the last call wins).

Migration, authored by the application for the bespoke migrator as `Migrations/NNN-add-dead-letter-messages/Apply.sql`, with `Rollback.sql` = `DROP TABLE IF EXISTS dead_letter_messages;`:

```sql
CREATE TABLE IF NOT EXISTS dead_letter_messages (              -- IDurableDeadLetterRepository: what the consume pipeline gave up on
    message_id       varchar(200) NOT NULL,
    source           varchar(400) NOT NULL,                    -- DeadLetterRecord.Destination: the endpoint, else the envelope destination
    endpoint         varchar(400) NULL,                        -- DeadLetterRecord.Endpoint: a redrive is addressed to it alone
    reason           text         NOT NULL,
    exception_type   varchar(500) NULL,
    type             varchar(500) NOT NULL,
    wire_type        varchar(500) NULL,
    content_type     varchar(100) NOT NULL,
    payload          bytea        NOT NULL,
    envelope_json    text         NOT NULL,                    -- carries the wod-dl-redrive-count marker in its headers
    dead_lettered_at timestamptz  NOT NULL,
    redrive_count    int          NOT NULL,
    last_redriven_at timestamptz  NULL,
    state            varchar(20)  NOT NULL,                    -- dead_lettered | quarantined
    CONSTRAINT pk_dead_letter_messages PRIMARY KEY (message_id)
);
CREATE INDEX IF NOT EXISTS ix_dead_letter_messages_source ON dead_letter_messages (source, dead_lettered_at);
CREATE INDEX IF NOT EXISTS ix_dead_letter_messages_dead_lettered_at ON dead_letter_messages (dead_lettered_at);
```

- **Store first.** With a durable store registered, the consume pipeline writes each dead letter to it and only then acknowledges the broker. The envelope uses the same stored-envelope codec as `scheduled_messages` (columns for what an operator filters on, `envelope_json` for the rest, `payload` for the wire bytes), so a claim-checked or compressed body is kept byte for byte.
- **What stays in the broker's own dead-letter queue.** A store write that fails (the pipeline logs 6086 and settles natively), a message the transport cannot parse, Redis Streams' own delivery-limit exhaustion, and Service Bus `MaxDeliveryCount`. Nothing drains that queue into the table yet.
- **Key.** `message_id` is the primary key, so a second death of one message is an upsert (the latest reason, instant and exception win). A concurrent first death of one id repeats once as an update.
- **Browse.** SQL narrows on source, time and state; exception type, reason and the effective redrive count are the query's own `Matches`, so the meaning equals the in-memory store's. A row whose type this process no longer knows (or whose JSON is broken) is still listed, with its payload as the body (log 6088), and can be purged but not redriven: the admin reports `Failed` and keeps the row.
- **Redrive.** `ReplayAsync` sends first and deletes the row only when its `dead_lettered_at` still matches what it loaded, so a fresh death of the same message is kept and a crash in between repeats the send under the same message id, which the inbox dedupes (at least once). The copy has `DeliveryCount` reset to 0 and is addressed to the endpoint that gave it up (`wod-target-endpoint`, and its own key as the destination where the topology binds it). The admin stamps the `wod-dl-redrive-count` marker through `UpdateAsync`, which rewrites `envelope_json` and leaves the payload as stored; a quarantined row is the redrive cap's verdict.
- **Retention.** None automatic: a dead letter is a message the system failed to handle, so `IDeadLetterAdmin.PurgeAsync` (for instance with `DeadLetteredBeforeUtc`) is the retention tool.
- **One service per table.** A message type has one endpoint per service, so an id dies at one endpoint at most; two services sharing the table would overwrite each other's rows. The outbox and the scheduled store assume the same.
- **Parked rows stay apart.** Parked `outbox_messages` rows (redriven by `IOutboxRedrive`) and parked `scheduled_messages` rows stay in their own tables; this table holds only consume-side dead letters.
- **Admin refusal.** `AddDeadLetterAdmin()` on a broker host without a durable store refuses to start (`DeadLetterAdminRequirement`), because the admin would always list nothing. The in-memory transport is unchanged.

## Retry, backoff and redrive

- **Transport failure** — a publish that throws bumps the row's `attempts`, records the error and sets `next_attempt_on_utc` = now + `min(RetryMaxDelay, RetryBaseDelay × 2^(attempts−1))` × a jitter in [0.5, 1) (defaults 5 s base, 15 min cap). The batch **stops** at that row: the rest keep their attempts and are claimed on the next pass, so a broker outage spends one attempt per backoff window rather than one per poll.
- **Unknown type** — a `type` token this replica does not resolve may be an event of a newer version, so during a rolling deploy it is treated as a failed attempt: `attempts` is counted, `next_attempt_on_utc` is set with the same backoff, and a warning names the type (log 6202). The batch **goes on** (the next row may resolve). A replica that knows the type publishes the row once it is due; the row is parked only when `attempts` reaches `MaxDispatchAttempts` **and** the row is older than `MinAgeBeforePark` (default 24 h from `occurred_on_utc`), so the rolling-deploy window is a day by default; raise `MinAgeBeforePark` for a slower rollout.
- **Poison** — a content type that does not match the serializer, an undecodable payload or malformed `headers_json` can never succeed on any replica; the row is parked at once.
- **Park budget** — a failing row (publish fault or unknown type) is parked only when **both** `attempts >= MaxDispatchAttempts` **and** the row is older than `OutboxDispatcherOptions.MinAgeBeforePark` (default 24 h, measured from the row's `occurred_on_utc`). Until then it keeps retrying at the capped backoff (`RetryMaxDelay`, 15 min by default), so a continuous broker outage shorter than a day parks nothing; with the old attempts-only rule the defaults parked a row after about 18-36 minutes. Set it to `TimeSpan.Zero` to park on attempts alone.
- **Parked** — a row stopped at the park budget or as poison has `processed_on_utc` stamped and its `error` kept. It is never claimed again until redriven.
- **Redrive** — `IOutboxRedrive.RedriveAsync(messageId?, ct)` resets `processed_on_utc`, `attempts`, `error` and `next_attempt_on_utc` of one parked row (or every parked row when `messageId` is `null`) so the dispatcher sends them again. It is a deliberate operator call; nothing unparks automatically. Fix the cause first (register the type, restore the serializer).
- **Shutdown** — when the host stops mid-batch the dispatcher stops between rows, then saves the stamps of the rows already published and commits the claim on a token that shutdown does not cancel, bounded by `SettleTimeout` (10 s), so a graceful stop does not republish them.

## Inbox retention

`AddEfInbox<TContext>(o => …)` also registers a periodic job (`ef-inbox-prune:{TContext}`, the SDK's `AddPeriodicJob` primitive) that deletes `inbox_messages` rows whose `seen_at_utc` is older than `EfInboxOptions.Retention` (default 14 days — keep it longer than the broker's redelivery horizon), `PruneBatchSize` (1000) rows per statement, every `PruneInterval` (1 hour). `IInboxPruner.PruneAsync` runs one pass on demand. `EfInboxProcessor` runs its transaction inside the context's execution strategy, so it works under `UseNpgsqlConventional`; a transient database fault replays the unit, so a handler can run again, as it can after any broker redelivery. Calling `AddEfInbox<TContext>` again for the same context type changes nothing (the first call's options win); a second, different context whose type has the same `Name` throws on the duplicate job name, since one host has one `IInboxProcessor`.

## See also

- Ports: [`../IOutbox.cs`](../IOutbox.cs) · [`../OutboxRecord.cs`](../OutboxRecord.cs) · [`../IOutboxDispatcher.cs`](../IOutboxDispatcher.cs)
- Pluggable EF interceptors: `Data/EntityFrameworkCore/Interceptors/` (`AddEfSaveChangesInterceptor<T>()`)
