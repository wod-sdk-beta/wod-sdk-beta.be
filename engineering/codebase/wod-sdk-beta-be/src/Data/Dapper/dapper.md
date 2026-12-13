# Dapper

*Last updated: 2026-09-26*

Included in `WoD.Sdk.Beta.Be`. `AddDapperConventions()` configures underscore matching,
`DateOnly` and list type handlers. `SqlNamingOptions` controls generated identifiers per repository.
Register global type handlers before queries; do not change them per request.

## Connections and units

Register a shared `DbDataSource` with `AddDataSourceConnectionFactory()`.
Independent operations open and dispose factory connections. Optional `AddDataSession<TContext>()`
lets DI-created repositories borrow the active EF connection and transaction.
Hand-written SQL participates explicitly:

```csharp
await using var lease = await session.OpenConnectionAsync(connectionFactory, ct);
var rows = await lease.Connection.QueryAsync<Channel>(
    new CommandDefinition(sql, parameters, transaction: lease.Transaction, cancellationToken: ct));
```

Direct factory calls remain autonomous. Dispose a lease before completing its unit.
See [data sessions](../Sessions/sessions.spec.md) for nesting and rollback recovery.

## Generated CRUD

`AddDapperRepository<TEntity, TId>()` registers single-table operations for entities implementing
`IEntityWithId<TId>` and `IHasTableName`. Ambient tenants scope generated CRUD; no ambient tenant
means an explicit unscoped system/admin operation.

All generated reads and updates exclude rows whose `IDeletedTimeAuditable.DeletedAt` is set (`deleted_at IS NULL`); a specialized
administrative repository can override `IncludeSoftDeleted`. A generated delete of such an entity runs
`UPDATE ... SET deleted_at = @now WHERE ... AND deleted_at IS NULL`, as the EF repository does (no `DeletedBy`: the repository
has no actor); `PurgeByIdAsync(id)` is the physical `DELETE`. Custom SQL owns equivalent tenant and soft-delete predicates.

An update or `DeleteAsync(entity)` that finds no live row (missing, another tenant's or soft-deleted) returns a `NotFound`
failure; a row that exists but carries another token still raises `ConcurrencyConflictException`. `DeleteByIdAsync` reports
a miss as `false`.

PostgreSQL `IHasXmin` reads explicitly select `xmin`. Insert/update property lists omit that
store-generated column. Insert does not refresh its value: re-read before EF attachment.
The scalar Dapper-read → attach unchanged → mutate → EF-save path is tested against PostgreSQL.

The SQL a repository generates is built once per repository, not per call: the insert column list, the update `SET` list, the token predicates and the read columns
(the insert and update lists on first use, so an overridden `ExcludedOnInsert` / `ExcludedOnUpdate` may read state its own constructor sets).
`CreateRangeAsync` sends multi-row `INSERT … VALUES (…), (…)` statements — at most 1,000 rows and 65,535 bound parameters each, so 2,000 rows of 100 columns go in
chunks of 655 — instead of one statement per row. A counter concurrency token may be a nullable integer (`int?`, `uint?`, `long?`); a row stored as NULL
still updates and deletes: the check reads `counter IS NOT DISTINCT FROM @Counter` (so NULL matches NULL, never another value) and the update sets
`counter = COALESCE(counter, 0) + 1`, so a NULL counter counts as 0 and becomes 1 on the first update. A non-nullable counter keeps `counter = @Counter` and `counter + 1`.
`IS NOT DISTINCT FROM` needs PostgreSQL or SQL Server 2022 and later; SQL Server before 2022 needs a non-nullable counter.

Every generated write returns a `Result`; `CreateAsync`, `CreateRangeAsync` and `UpdateAsync` run the entity's `IValidator<TEntity>` first and return its `ValidationError` without writing
([write guard](Repositories/repositories.md#write-guard)).

Generated `UpdateAsync` and `DeleteAsync(entity)` check the entity's concurrency token and raise
`ConcurrencyConflictException` (mapped to 409) when another writer got there first:

| Token | Update | Delete |
|---|---|---|
| `IVersioned` | `WHERE version = @Version`, sets `version + 1`; the entity's `Version` follows | same check |
| `IHasXmin` | `WHERE xmin = …`, `RETURNING xmin`; the entity's `Xmin` is refreshed | same check |
| `IRowVersioned` | `WHERE row_version = @RowVersion`, `OUTPUT INSERTED.row_version` (SQL Server) | same check |

`DeleteByIdAsync(id)` and `PurgeByIdAsync(id)` carry no token and stay unchecked. Unsigned columns (`uint` tokens) bind as
`long`, since neither Npgsql nor SqlClient accepts unsigned parameters.

A registered `EntitySpec` (`AddEntitySpecs`) shapes the generated SQL: table and column names, ignored properties,
store-written columns, token, soft-delete and tenant properties; reads then list every column with an alias, so no naming
convention is needed. Without one, the marker interfaces and the snake_case convention apply as before. See
[specs](../Specs/specs.md).

This remains a reflection-based single-table repository. EF value converters, owned graphs,
partial projections, row locking and full-row provenance are not inferred from the EF model.
Use bespoke SQL or EF for those contracts.
