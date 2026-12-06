# WoW.Two.Sdk.Beta.Be.Testing.Data.Architecture

> Architecture test bases over an EF model — the mapped-entity naming rule (`MappedEntityNamingTestBase`).

Part of the `WoW.Two.Sdk.Beta.Be.Testing.Data` package. The model-side counterpart of `EntityNamingTestBase` in base `Testing`: it checks what a `DbContext` maps instead of what implements `IEntity`.

## `MappedEntityNamingTestBase`

Fails when an entity type in `context.Model.GetEntityTypes()` does not end with `Entity` (entity convention § Type name). It skips owned types, shared-type entity types (many-to-many joins and other `Dictionary<string, object>` property bags) and any type with no CLR type named in code.

```csharp
using WoW.Two.Sdk.Beta.Be.Testing.Data.Architecture;

public sealed class MappedEntityNamingTests : MappedEntityNamingTestBase
{
    protected override DbContext CreateContext() =>
        new OrderDbContext(new DbContextOptionsBuilder<OrderDbContext>()
            .UseNpgsql("Host=unused;Database=unused")
            .Options);
}
```

| Member | Use it for |
|---|---|
| `CreateContext()` | the context whose model is checked; the test disposes it |
| `Exemptions` | full type names (`Type.FullName`) the repo exempts; empty by default |
| `MappedEntities_ShouldEndWithEntity()` | the rule — fails listing every offending full type name |

- Building the model never opens a connection, so pass provider options with any well-formed connection string — the host need not exist, and no container or Docker is involved.
- Exemptions follow the same rule as `EntityNamingTestBase`: one entry per type, its reason in a comment beside it.
