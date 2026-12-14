# WoD.Sdk.Beta.Be.Data.Abstractions

> Entity contracts for persisted domain types. **Zero ORM deps** — reference from your Domain assembly without pulling EF Core.

`ICreateRepository<TEntity>` exposes single and batch inserts. `IUpdateRepository<TEntity>` exposes a single
update. A domain can combine these with `IReadRepository<TEntity, TId>` without exposing deletion.
`IWriteRepository<TEntity, TId>` combines both write capabilities with deletion.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Data.Abstractions
```

## Contract layers

The package layers in three tiers:

| Tier | Interfaces | Role |
|---|---|---|
| **1. Marker** | `IEntity` | Every persisted domain type. Empty marker. |
| **2. Identity shape** | `IEntityWithId<TId>`, `IEntityWithCompositeKey`, `IEntityWithoutKey` | Single-column key, composite key, or keyless read shape. |
| **3. Traits** | `ICreatedTimeAuditable`, `ICreatedActorAuditable<TActorId>`, `IUpdatedTimeAuditable`, `IUpdatedActorAuditable<TActorId>`, `IDeletedTimeAuditable`, `IDeletedActorAuditable<TActorId>`, `IHasTenant<TTenantId>`, `IRowVersioned`, `IHasXmin`, `IVersioned` | Opt-in capabilities. All derive from `IEntity`. |

## Full reference

| Interface | Members | Wired by |
|---|---|---|
| `IEntity` | (marker) | Base for all persisted types |
| `IEntityWithId<TId>` | Inherits `Id` from `IHasId<TId>` | EF Core via `HasKey`, repositories and specifications |
| `IEntityWithCompositeKey` | (marker) | A provider maps a key spanning multiple columns |
| `IEntityWithoutKey` | (marker) | A provider maps a keyless view or query |
| `ICreatedTimeAuditable` | `CreatedAt` (stamped once on insert, never changed) | `…Data.EntityFrameworkCore.Audit` |
| `ICreatedActorAuditable<TActorId>` · `ICreatedActorAuditable` | `CreatedBy` | `…Data.EntityFrameworkCore.Audit` |
| `IUpdatedTimeAuditable` | `UpdatedAt` (stamped on every update) | `…Data.EntityFrameworkCore.Audit` |
| `IUpdatedActorAuditable<TActorId>` · `IUpdatedActorAuditable` | `UpdatedBy` | `…Data.EntityFrameworkCore.Audit` |
| `IDeletedTimeAuditable` | `DeletedAt` (deleted once set; `deleted_at timestamptz NULL`) | `…Data.EntityFrameworkCore.SoftDelete` |
| `IDeletedActorAuditable<TActorId>` · `IDeletedActorAuditable` | `DeletedBy` (nullable; set and cleared together with `DeletedAt`) | `…Data.EntityFrameworkCore.SoftDelete` |
| `IHasTenant<TTenantId>` | `TenantId` | `…Tenancy.PerRow` (P5) |
| `IRowVersioned` | `RowVersion` | `…Data.EntityFrameworkCore.SqlServer` |
| `IHasXmin` | `Xmin` | `…Data.EntityFrameworkCore.Postgres` |
| `IVersioned` | `Version` | `…Data.EntityFrameworkCore` (any provider) |
| `SystemUser` (static) | `Id` — the fixed actor id of a write no person made: a seed, a sync, a worker | `SystemCurrentUserService` in `…Data.EntityFrameworkCore.Audit`, via `AddEfCoreAuditInterceptor<SystemCurrentUserService>()` |

## Usage

### Minimal entity

```csharp
public sealed record Channel : IEntityWithId<Guid>
{
    public required Guid Id { get; init; }
    public required string Slug { get; init; }
    public required string Name { get; init; }
}
```

### Auditable + soft-deletable

```csharp
public sealed record Channel : IEntityWithId<Guid>, ICreatedTimeAuditable, IUpdatedTimeAuditable, IDeletedTimeAuditable
{
    public required Guid Id { get; init; }
    public required string Slug { get; init; }
    public required string Name { get; init; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}
```

### Append-only entity (creation traits only)

```csharp
public sealed record AuditLogEntry : IEntityWithId<Guid>, ICreatedTimeAuditable, ICreatedActorAuditable
{
    public required Guid Id { get; init; }
    public required string Action { get; init; }

    public DateTimeOffset CreatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    // no UpdatedAt / UpdatedBy — immutable after insert
}
```

### Max-stacked entity

```csharp
public sealed record Order :
    IEntityWithId<Guid>,
    ICreatedTimeAuditable, ICreatedActorAuditable, IUpdatedTimeAuditable, IUpdatedActorAuditable,
    IDeletedTimeAuditable, IDeletedActorAuditable,
    IHasTenant<Guid>, IHasXmin
{
    public required Guid Id { get; init; }
    public required Guid TenantId { get; set; }
    public required decimal Total { get; init; }

    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid CreatedBy { get; set; }
    public Guid UpdatedBy { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public uint Xmin { get; set; }
}
```

### Strongly-typed ID (Vogen)

```csharp
[ValueObject<Guid>]
public readonly partial struct OrderId;

public sealed record Order : IEntityWithId<OrderId>, ICreatedTimeAuditable, IUpdatedTimeAuditable
{
    public required OrderId Id { get; init; }
    // …
}
```

## Design notes

- **`IEntity` is marker-only** — no `Id` member. Use `IEntityWithId<TId>` for entities; reserve raw `IEntity` for projections / views that genuinely lack a single PK.
- **`TId : notnull, IEquatable<TId>`** — Guid, int, long, string, Vogen IDs all satisfy. Enables boxing-free PK equality.
- **No `TableName` on `IEntity`** — storage names belong in `IEntityTypeConfiguration<T>` (EF Core) or `[Table]` attribute (Dapper).
- **All traits derive from `IEntity`** — the marker propagates transitively; consumers rarely write `: IEntity` directly.
- **Audit splits by lifecycle phase and dimension** — each of `ICreated…`, `IUpdated…`, `IDeleted…` comes as a `Time` trait and an `Actor` trait, named `I{Verb}{Dimension}Auditable`. No interface combines two traits; an entity lists the ones it has. Append-only entities (outbox, events, logs, raw ingestion) implement only the creation traits — no phantom `UpdatedAt`.
- **Actor ids are value types** — `I{Created,Updated,Deleted}ActorAuditable<TActorId>` constrain `TActorId : struct` (Guid, int, long, Vogen struct); the plain form fixes `Guid`, which is what the interceptors stamp.
- **Soft delete is `DeletedAt` alone** — set means deleted, null means live. `DeletedBy` is nullable, set together with `DeletedAt` when an actor is known and cleared together with it on restore.
- **Concurrency markers** — `IRowVersioned` (SqlServer, `byte[]`), `IHasXmin` (Postgres, `uint`), and `IVersioned` (portable numeric, `uint`) are separate; pick the one matching your provider. EF Core checks them (`AppDbContextBase` increments `IVersioned`); the Dapper repository checks them too and raises `ConcurrencyConflictException`.

## See also

- `WoD.Sdk.Beta.Be.Data.EntityFrameworkCore` — base DbContext + scanner
- `WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Audit` — wires the audit interfaces
- `WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.SoftDelete` — wires the soft-delete interfaces
- `wod-ws/conventions/development/backend/persistence/entities.md` — entity-level documentation + trait usage rules
