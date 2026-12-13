# Tenancy

*Per-request tenant resolution + ambient context, with per-row (shared-DB) isolation on the existing `IHasTenant<string>` contract.*

Namespace root: `WoD.Sdk.Beta.Be.Tenancy`. Builds on the Data vector's `IHasTenant<TTenantId>` contract; the SDK convention is string tenant ids (subdomain/header/claim are strings).

## Surface

| Folder | Surface | Role |
|---|---|---|
| `Core/` | `AddTenancy(o => …)`, `UseTenantResolution()`, `ITenantIdService` → `TenantResolution(TenantId, Source, IsConflict)` | Resolve tenant (claim/route/header/subdomain) → ambient context; 403 `tenant_mismatch` on a conflict, 404 `tenant_unknown` on an unknown tenant |
| `Core/` | `ITenantContext` / `AmbientTenantContext`, `ITenantRepository` / `InMemoryTenantRepository`, `TenantInfo` | AsyncLocal-backed current tenant + tenant registry |
| `PerRow/` | `AddTenantRowStamping()`, `ModelBuilder.ApplyTenantFilter(ctx)` | Stamp inserts, scope updates and deletes to the tenant without reading (`TenantId` concurrency token), isolate reads via query filter |
| `Data/Dapper/Repositories/` | `DapperRepository<TEntity,TId>` | Stamp and isolate generated Dapper CRUD when `ITenantContext` is registered |

## Quickstart

```csharp
builder.Services
    .AddTenancy(o =>
    {
        o.UseClaim = true;                     // authenticated tenant_id claim
        o.RequireTenant = false;               // true: a write to a tenant row with no tenant in scope throws
        o.KnownTenants.Add(new TenantInfo { Id = "acme", Name = "Acme Inc" });
    })
    .AddTenantRowStamping();                    // auto-stamp TenantId on inserts

app.UseAuthentication();
app.UseTenantResolution();   // after auth (for claim resolution), before endpoints

// In your DbContext.OnModelCreating(mb) — mb is filtered per current tenant:
protected override void OnModelCreating(ModelBuilder mb)
{
    base.OnModelCreating(mb);
    mb.ApplySoftDeleteFilter();
    mb.ApplyTenantFilter(_tenantContext);   // inject ITenantContext into the context
}
```

Entities opt in by implementing `IHasTenant<string>` (from `Data.Abstractions`).

## Design notes

- `ITenantContext` is an **AsyncLocal-backed singleton** — readable from singleton EF interceptors and query filters, and correct with DbContext pooling (the filter re-reads the ambient value per query).
- Claim resolution is the default. Header resolution requires a trusted gateway that overwrites the header; subdomain resolution requires host validation.
- The middleware clears ambient tenant state before and after every request, including exceptional exits.
- The claim wins. A route, header or subdomain id that differs from a present claim (compared ordinally) is a conflict: the middleware answers 403 ProblemDetails (`Forbidden`, detail `tenant_mismatch`) and the request never reaches the pipeline. Without a claim, the first enabled source with a value wins.
- A tenant that `ITenantRepository.FindAsync` does not know answers 404 (`NotFound`, detail `tenant_unknown`), whichever source named it; the ambient tenant is never set to an unknown id. Tenant ids compare ordinally (case-sensitive) everywhere, including the default `InMemoryTenantRepository`: `TENANT-A` is not `tenant-a`, so a case-only difference from the claim is a 403 `tenant_mismatch` and a case-only difference from a known tenant is a 404. With the default in-memory store an empty `KnownTenants` means every tenant is unknown (404); supply the tenants or a custom `ITenantRepository`.
- Inserts overwrite any supplied `TenantId`. Updates and deletes are scoped without reading the stored row: `ApplyTenantFilter` marks `TenantId` a concurrency token and `TenantStampInterceptor` sets its original value to the current tenant, so the `UPDATE`/`DELETE` carries `WHERE tenant_id = @current`. A row of another tenant (or with a `NULL` tenant) matches nothing and `SaveChanges` throws `DbUpdateConcurrencyException`, with no `SELECT` per row; with no tenant in scope a `NULL`-tenant row is an ordinary system write and succeeds. A `TenantId` an update carries is never written: the interceptor resets it to the scope tenant (the tracked entity shows the scope tenant after the save). One synchronous core serves `SaveChanges` and `SaveChangesAsync`.
- The tenant predicate rides the concurrency-token mechanism beside the entity's one row-version token: an entity still carries at most one of `IVersioned`, `IHasXmin` and `IRowVersioned` ([entity contracts](../../../../../../../../conventions/development/backend/dotnet/core/mla/domains/persistence/entities/entity-contracts.md)), and `TenantId` is the scope predicate on top of it, not a second row version. On Postgres with `IHasXmin` the `UPDATE`/`DELETE` carries both `tenant_id` and `xmin` in its `WHERE`: two contexts of one tenant editing the same row get the ordinary `DbUpdateConcurrencyException`, a stale `xmin` write is refused and a fresh write passes (`TenantXminConcurrencyTests`).
- A context that registers the interceptor but never calls `ApplyTenantFilter` cannot scope writes: an update or delete of a tenant row with a tenant in scope throws `InvalidOperationException` naming `ApplyTenantFilter`.
- Generic Dapper CRUD stamps tenant writes and includes the tenant in every generated read/write predicate.
- Hand-written Dapper SQL owns its tenant predicate; implementing `IHasTenant<string>` alone cannot scope arbitrary SQL.
- No tenant in scope → write enforcement and the filter are inert (all rows) — reserve this for explicit system/admin paths. `TenancyConventionOptions.RequireTenant = true` closes that door for writes: an added, modified or deleted `IHasTenant<string>` entry with no tenant in scope throws `InvalidOperationException` (reads stay unfiltered).
- The `"Tenant"` query filter is a **named** filter (EF Core 10), so it co-exists with the default soft-delete filter.
- Resolution order: claim → route → header → subdomain (enable per `TenancyConventionOptions`).

## Roadmap (not yet built)

- Finbuckle adapter · per-tenant cache-key prefix (pairs with Caching) · per-tenant config overlay.
- Per-database and per-schema tenancy are ruled out: tenants are rows of the owner's set (migrations spec M55).
