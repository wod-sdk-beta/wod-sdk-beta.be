# WoW.Two.Sdk.Beta.Be.Testing.Architecture

> Architecture test bases a repo adopts by subclassing — the first is the entity naming rule (`EntityNamingTestBase`).

Part of the `WoW.Two.Sdk.Beta.Be.Testing` package. Every backend repo carries an architecture test tier that reads assemblies, never a database, network or container; a shared rule comes from here as a base class, never as a copy. Rule source: `wow-two-ws/conventions/development/backend/dotnet/core/mla/constructs/architecture-tests.md`.

## `EntityNamingTestBase`

Fails when an entity type does not end with `Entity` (entity convention § Type name). It finds entities by what they are — every non-abstract class, record or struct implementing `IEntity`, directly or through `IEntityWithId<TId>` and the other entity traits — never by folder.

```csharp
using System.Reflection;
using WoW.Two.Sdk.Beta.Be.Testing.Architecture;

public sealed class EntityNamingTests : EntityNamingTestBase
{
    protected override IEnumerable<Assembly> Assemblies => [typeof(OrderEntity).Assembly];
}
```

| Member | Use it for |
|---|---|
| `Assemblies` | the assemblies whose entities are checked; an empty list fails instead of passing on nothing |
| `Exemptions` | full type names (`Type.FullName`) the repo exempts; empty by default |
| `Entities_ShouldEndWithEntity()` | the rule — fails listing every offending full type name |

- A generic entity is judged by its name without the arity suffix: `TagEntity<T>` passes, `PagedRow<T>` is reported as ``…PagedRow`1``.
- Override `Exemptions` with one entry per type and its reason in a comment beside it — never a silent filter.

```csharp
protected override IReadOnlySet<string> Exemptions { get; } = new HashSet<string>
{
    "Orders.Legacy.OrderRow", // table-mapped row kept for the v1 import until the migration drops it
};
```

To check the entities an EF model maps, use `MappedEntityNamingTestBase` in the Testing.Data package.
