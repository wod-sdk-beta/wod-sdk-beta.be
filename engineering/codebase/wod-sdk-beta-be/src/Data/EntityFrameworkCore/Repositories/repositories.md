# EF Core repositories

> Thin generic CRUD repository over a DbContext. Id-keyed. Verb convention: **Create / Update / Delete / Get** — uniform across providers.

Namespace: `WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories`
Contracts: `WoD.Sdk.Beta.Be.Data.Abstractions` (`IRepository<TEntity, TId>`, `IReadRepository<TEntity, TId>` — zero-dep).
Every write returns a `Result` and starts with the entity's validator — see [Write guard](#write-guard).

## Why these verbs

- **Create** — bring a new entity into existence (persist a new row). *Not* "Add" — `Add` is reserved ecosystem-wide for membership/collection ops (add user to group).
- **Get** — the universal read. Composes: `GetById`, `GetAll` (and future `GetByFilter`). Not `List` (breaks on `ListById`), not `Fetch` (implies remote).
- **Update / Delete** — as expected; plus id-based `DeleteByIdAsync`.

## Surface

```csharp
// read
Task<TEntity?>              GetByIdAsync(TId id, ct);
Task<IReadOnlyList<TEntity>> GetAllAsync(ct);
Task<bool>                  ExistsAsync(TId id, ct);
Task<int>                   CountAsync(ct);
// write — each returns a Result; create, create-range and update validate first
Task<Result<TEntity>> CreateAsync(TEntity e, ct);        // the entity on success (store-generated values populated)
Task<Result>          CreateRangeAsync(IEnumerable<TEntity> es, ct);
Task<Result>          UpdateAsync(TEntity e, ct);
Task<Result>          DeleteAsync(TEntity e, ct);
Task<Result<bool>>    DeleteByIdAsync(TId id, ct);       // true when a row was removed, false if no such row
```

Entities must implement `IEntityWithId<TId>`. Reads honor global query filters (e.g. the SDK soft-delete filter). Each write persists immediately (`SaveChangesAsync`).

## Write guard

An eager write saves just the submitted rows. Supply foreign keys for related rows. A detached navigation
graph fails validation before attachment. A separate pending change in the context blocks the write with
an `InvalidOperationException` and remains available to its owner. Save that work first or use a separate
context. A rejected tracked update restores the row's original scalar values so a later save cannot write
the rejected edit. This does not clear the tracker.

The repository takes the entity's `IValidator<TEntity>` (the SDK contract, not FluentValidation) and runs it first in `CreateAsync`, `CreateRangeAsync` and `UpdateAsync`. A failure comes back as a failed `Result` carrying the validator's `ValidationError`, and nothing is written; deletes run no validator.

```csharp
var result = await repository.CreateAsync(product, ct);
return result.Match(created => Ok(created), error => Problem(error));   // error is the ValidationError
```

`CreateRangeAsync` validates every entity before writing any. When one is invalid the whole batch is rejected with one `ValidationError` whose field errors carry the entity's index in their path — `[1].Name` for the second entity's `Name`.

Validation is required. The registrations (`AddEfRepositories`, `AddEfWriteRepositories`, `AddEfRepository`) resolve the validator from the container, and resolving a repository for an entity with no registered `IValidator<TEntity>` throws an `InvalidOperationException` that names the entity and says to register its validator. `AddFluentValidatorsFromAssemblies()` registers `IValidator<>` for every entity. A repository built by hand takes the validator as its second constructor argument.

## Tracked writes

Load, modify and save the same tracked entity instance. Assign accepted properties or invoke domain operations,
then pass that instance to `UpdateAsync`; the repository lets EF retain original concurrency values and
property-level change tracking without calling `DbSet.Update`.

```csharp
var product = await repository.GetByIdAsync(id, ct);
product!.Name = request.Name;
var result = await repository.UpdateAsync(product, ct);   // a failed Result carries the ValidationError
```

Do not pass `product with { Name = request.Name }` while `product` is tracked. The repository rejects that
duplicate-key replacement instead of merging it, detaching the original or clearing the tracker.

A detached instance remains an explicitly supported update path when no same-key instance is tracked.
`UpdateAsync` attaches it through `DbSet.Update`, which marks its complete mapped state as modified; use it only
when that full-state write is the intended operation.

## Usage

```csharp
builder.Services.AddEfRepositories<AppDb>();

public sealed class ProductsService(IRepository<Product, Guid> repo)
{
    public Task<Result<Product>> Add(Product p, CancellationToken ct) => repo.CreateAsync(p, ct);
    public Task<Product?> Find(Guid id, CancellationToken ct) => repo.GetByIdAsync(id, ct);
}
```

### Custom query methods

Subclass for entity-specific reads, then register the concrete type:

```csharp
public sealed class ProductRepository(AppDb db, IValidator<Product> validator) : EfRepository<Product, Guid>(db, validator)
{
    public Task<List<Product>> InStock(CancellationToken ct) =>
        Set.Where(p => p.Stock > 0).ToListAsync(ct);
}

builder.Services.AddEfRepository<ProductRepository, Product, Guid>();
```

## Scope (deliberately thin)

Covers id-based CRUD — the 80% case. **Complex/composable queries** (filter + sort + page + include reuse) are written as plain LINQ in a subclass, or as Dapper SQL (with `SqlNamingMapper`) on the hot path. The SDK does **not** ship a Specification abstraction: it's `IQueryable`-bound and can't lower to Dapper, so it would split the query story across providers. If composable specs are ever needed, they'll arrive as a standalone opt-in package.
