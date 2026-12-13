# Dapper repositories

> Thin generic CRUD repository on the Dapper hot path. Same `Create / Update / Delete / Get` vocabulary as the EF repo — SQL generated from `IHasTableName` + `SqlNamingMapper` + reflected properties.

Namespace: `WoD.Sdk.Beta.Be.Data.Dapper.Repositories`
Contracts: `IRepository<TEntity, TId>` / `IReadRepository<TEntity, TId>` (same as EF — interchangeable at the call site).
Every write returns a `Result` and starts with the entity's validator — see [Write guard](#write-guard).

## Requirements

The entity must declare **both** `IEntityWithId<TId>` and `IHasTableName`:

```csharp
public sealed class Product : IEntityWithId<Guid>, IHasTableName
{
    public static string TableName => "products";
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public long PriceUsd { get; set; }     // ← maps to column price_usd
}
```

## Usage

```csharp
builder.Services.AddDataSourceConnectionFactory();   // or AddDbConnectionFactory<TFactory>()
builder.Services.AddDapperRepository<Product, Guid>();

public sealed class ProductsService(IRepository<Product, Guid> repo)
{
    public Task<Result<Product>> Add(Product p, CancellationToken ct) => repo.CreateAsync(p, ct);
    public Task<Product?>        Find(Guid id, CancellationToken ct)  => repo.GetByIdAsync(id, ct);
}
```

`AddDapperRepository` calls `AddDapperConventions()` for you (idempotent) — so snake_case columns bind to PascalCase properties. Without it, multi-word columns silently read as defaults.

## Write guard

The repository takes the entity's `IValidator<TEntity>` (the SDK contract, not FluentValidation) and runs it first in `CreateAsync`, `CreateRangeAsync` and `UpdateAsync`. A failure comes back as a failed `Result` carrying the validator's `ValidationError`, and nothing is written; `DeleteAsync` and `DeleteByIdAsync` run no validator. `DeleteByIdAsync` returns `Result<bool>` — `true` when a row was removed.

`CreateRangeAsync` inserts through `DapperInsertBatcher`: one multi-row `INSERT … VALUES (…), (…)` per chunk of at most 1,000 rows and 65,535 parameters (parameters `@p{row}_{column}`), on the session's connection when one is registered. Atomicity is the caller's: inside a session unit every chunk joins its transaction, so a failing later chunk and the rollback leave no rows (`InsertRange_ShouldLeaveNoRows_WhenALaterBatchFails`); without a session the chunks are separate statements, so a failure in a later chunk leaves the earlier ones written. Wrap the call in a session unit to make it atomic. A SQL Server table with more than 2,100 bound values per statement needs a smaller batch from the caller.

`CreateRangeAsync` validates every entity before inserting any. One invalid entity rejects the whole batch with one `ValidationError` whose field errors carry the index in their path — `[1].Name` for the second entity's `Name`.

Validation is required for writes. `AddDapperRepository` and the concrete-subclass overload resolve `IValidator<TEntity>` from the container, and resolving a repository for an entity with no registered validator throws an `InvalidOperationException` that names the entity and says to register its validator. `AddFluentValidatorsFromAssemblies()` registers `IValidator<>` for every entity. A repository built by hand takes the validator as its second constructor argument, after the connection factory.

`AddDapperReadRepository` is the exception: it registers a read-only type that implements `IReadRepository<TEntity, TId>` only, so it needs no validator and a CQRS read side can map projection models that have none. It shares its SELECT code with `DapperRepository` (the soft-delete filter, tenant scope and session join are written once).

## Generated SQL

| Method | SQL |
|---|---|
| `GetByIdAsync` | `SELECT * FROM products WHERE id = @id` |
| `GetAllAsync` | `SELECT * FROM products` |
| `ExistsAsync` | `SELECT EXISTS (SELECT 1 FROM products WHERE id = @id)` |
| `CountAsync` | `SELECT COUNT(*) FROM products` |
| `CreateAsync` | `INSERT INTO products (id, name, price_usd) VALUES (@Id, @Name, @PriceUsd)` |
| `UpdateAsync` | `UPDATE products SET name = @Name, price_usd = @PriceUsd WHERE id = @Id` |
| `DeleteByIdAsync` | `DELETE FROM products WHERE id = @id` |

Columns come from every public read-write property, cased via `SqlNamingMapper.ColumnCase` (default snake).

## Identity / computed / store-generated columns

Subclass and override the exclusion hooks, then register the concrete type:

```csharp
public sealed class OrderRepository(IDbConnectionFactory f, IValidator<Order> validator) : DapperRepository<Order, long>(f, validator)
{
    // DB assigns the id (serial / identity) — keep it out of INSERT
    protected override IReadOnlyCollection<string> ExcludedOnInsert => [nameof(Order.Id)];
}

builder.Services.AddDapperRepository<OrderRepository, Order, long>();
```

`ExcludedOnUpdate` defaults to `[Id]` (the key is never in the SET list). `ExcludedOnInsert` defaults to empty.

## EF vs Dapper repo — which?

Same contracts, swap freely. EF repo for change-tracked write workflows; Dapper repo for the read-heavy hot path (no tracking overhead, raw SQL). Complex queries stay hand-written either way — subclass and add methods. The SDK ships no `IQueryable`/Specification layer (it can't lower to Dapper).

For entities implementing `IHasTenant<string>`, the generic Dapper repository consumes `ITenantContext` when tenancy is registered. It stamps the current tenant on inserts and updates, and adds the tenant predicate to reads, updates and deletes. With no tenant in scope, CRUD is unscoped for explicit system/admin work. Custom repository subclasses that serve tenant-owned rows must pass `ITenantContext` to the base constructor that takes the validator, naming and tenant context; hand-written SQL must add the same predicate itself.

## Provider notes

- **Postgres** (native `uuid`, `int`, text) — works as-is.
- **SQLite** stores `Guid` as TEXT; Dapper can't auto-cast `string`→`Guid` on read. Use native-typed keys (`int`/`long`) or register a Guid type handler if targeting SQLite with Guid keys.
