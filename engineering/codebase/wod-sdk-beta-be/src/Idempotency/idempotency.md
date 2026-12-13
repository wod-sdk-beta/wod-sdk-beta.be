# Idempotency

*Last updated: 2026-12-13*

Included in `WoD.Sdk.Beta.Be`. The idempotency store port `IIdempotencyRepository` and its three stores: in-memory (the
default), SQL and Redis. Namespaces `WoD.Sdk.Beta.Be.Idempotency`, `.Sql` and `.Redis`; before 2026-12 they lived in
`Mediator.Idempotency`.

The area depends on neither Mediator nor Web (`Architecture.Tests` `LayerRulesTests` guards it); the SQL store reads
`IDbConnectionFactory` from `Data.Abstractions`. Callers:

- the mediator's `DeduplicatingInterceptor` ([Mediator idempotency](../Mediator/Idempotency/idempotency.md)): keys, replay and transactions;
- Web's HTTP `Idempotency-Key` middleware ([Web idempotency](../Web/Idempotency/idempotency.md));
- the inbound webhook receiver, which stores delivery ids through the registered store.

## Ownership and replay

The repository atomically acquires a key and returns an ownership token. A concurrent operation
with that key receives an application conflict, without executing another handler. Only the owner
can store a replay response or release the reservation; a stale owner cannot disturb a later one.
A key acquired under one response type refuses another type with a conflict.

`AddIdempotencyStore(o => …)` registers the validated `IdempotencyOptions` (`Ttl`, one day; `PendingLease`, 5 minutes) and
the in-memory store unless another store is registered; `AddMediatorDeduplicatingInterceptor()` calls it. The default repository is one singleton per service provider.

The in-memory store keeps its responses in a private `MemoryCache`, not the shared `IMemoryCache`, so a cache clear such as
a reconnect's local eviction cannot drop a stored replay; it implements `IDisposable`. It expires a reservation after
`IdempotencyOptions.PendingLease`, so a lost callback cannot answer 409 until restart; it has no administrative reconciliation API.

## Durable repository

```csharp
using WoD.Sdk.Beta.Be.Idempotency.Sql;

services.AddPostgresPersistence(…);                 // or AddSqliteConnectionFactory: registers IDbConnectionFactory
services.AddMediatorDeduplicatingInterceptor();
services.AddSqlIdempotencyRepository(o => o.PendingLease = TimeSpan.FromMinutes(2));
```

- `SqlIdempotencyRepository` keeps records in one table on PostgreSQL or SQLite through the autonomous
  `IDbConnectionFactory`, outside the request transaction: every host sees an acquisition at once.
- Keys are stored as SHA-256 digests; responses as JSON, read back as the declared response type. `Result`, `Result<T>` and `AppResult<T>` serialize as
  `{kind, value|data|error}` and round-trip as their declared type (an `AppResult` context is not stored).
- An in-progress key holds a lease (`PendingLease`, 5 minutes); after it lapses another host may take the key over,
  and the late owner's store fails. Choose a lease longer than the slowest handler.
- Schema: run `CreateTableSql` in a migration, or `EnsureTableAsync()` in development and tests.
- `PurgeExpiredAsync()` deletes expired responses and lapsed leases; schedule it from a recurring job.

### Redis

```csharp
using WoD.Sdk.Beta.Be.Idempotency.Redis;

services.AddRedisIdempotencyRepository(o => o.ConnectionString = cfg.GetConnectionString("redis"));  // or the Idempotency:Redis section
```

- `RedisIdempotencyRepository` keeps one hash per key digest; Lua scripts make acquire, store and release atomic.
- An in-progress key expires with `PendingLease`, so a crashed host never blocks the retry; a late store is refused.
- It reuses a registered `IConnectionMultiplexer`, else connects with `ConnectionString`.
- Options come from the code callback, then the `Idempotency:Redis` section (formerly `Mediator:Idempotency:Redis`).

## Limits and replacement

This is process-local deduplication by default, not crash-safe or distributed exactly-once execution.
Restart, eviction and replay expiry permit another execution. Multiple hosts need a durable
`IIdempotencyRepository` registered before the default registration. Its acquire/store/release
operations must atomically enforce the ownership token, response contract and expiry.
Durable database effects and durable replay records need their own shared transaction.

The repository contract includes `Guid Ownership` and `ReleaseAsync`; custom implementations
must implement all three operations. No in-workspace consumer implemented the previous contract
in the September 26 sweep.
