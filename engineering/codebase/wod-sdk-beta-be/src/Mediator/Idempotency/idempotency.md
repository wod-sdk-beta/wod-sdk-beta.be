# Mediator idempotency

*Last updated: 2026-12-13*

Included in `WoD.Sdk.Beta.Be`. Opt in with `AddMediatorDeduplicatingInterceptor()`;
requests implement `IIdempotent`. The stores (`IIdempotencyRepository`, in-memory, SQL, Redis) live in their own area:
[Idempotency](../../Idempotency/idempotency.md), namespace `WoD.Sdk.Beta.Be.Idempotency`. Only `IIdempotent`, `DeduplicatingInterceptor` and
the registration stay in `WoD.Sdk.Beta.Be.Mediator.Idempotency`.

## Replay

The interceptor partitions keys by request type, server-owned tenant and principal where registered.
The caller supplies a stable operation key. Reusing it for a different payload still replays the
first response: payload fingerprinting is not provided.

Successful responses, including null references, replay for `IdempotencyOptions.Ttl` (one day by default; set it with
`AddMediatorDeduplicatingInterceptor(o => o.Ttl = …)`). The key names the request type by `FullName`, so a deploy that
bumps the assembly version keeps its keys. Every SDK result carrier implements `IResult`; failures and exceptions
release ownership. Custom failure carriers must implement `IResult` too.
Caller cancellation after a successful handler does not cancel replay publication.

## Transactions

```csharp
services.AddDataSession<ProductDbContext>();
services.AddMediator(typeof(Program).Assembly);
services.AddMediatorDataUnitInterceptor();
services.AddMediatorDeduplicatingInterceptor();
```

Mark transactional commands with `ITransactionalRequest` as well as `IIdempotent`.
Data units wrap deduplication: replay is published after the root transaction commits.
Rollback releases ownership; nested completion waits for the root. A failed result is never cached.

If commit outcome is uncertain, or storing a successful replay fails, retain the reservation.
Automatically releasing it would permit repeating an effect that may already have happened.
The caller receives a conflict on retry until the owner is reconciled or this process ends.

## Durable stores

`AddSqlIdempotencyRepository()` (`using WoD.Sdk.Beta.Be.Idempotency.Sql;`) and `AddRedisIdempotencyRepository()`
(`using WoD.Sdk.Beta.Be.Idempotency.Redis;`) replace the in-memory default: see [Idempotency](../../Idempotency/idempotency.md).
