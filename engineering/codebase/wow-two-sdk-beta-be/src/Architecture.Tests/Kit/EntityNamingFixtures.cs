using WoW.Two.Sdk.Beta.Be.Data.Abstractions;

namespace WoW.Two.Sdk.Beta.Be.Architecture.Tests.Kit;

/// <summary>
/// The fixture types <see cref="EntityNamingTestBaseTests"/> scans: this test assembly is the fixture assembly, so keep
/// every other <see cref="IEntity"/> type out of it.
/// </summary>
public static class EntityNamingFixtures
{
    /// <summary>Full-name prefix of every fixture type, nested types included.</summary>
    public const string Prefix = "WoW.Two.Sdk.Beta.Be.Architecture.Tests.Kit.EntityNamingFixtures+";

    // Bad names — the base must report each one.

    /// <summary>Implements <see cref="IEntity"/> directly.</summary>
    public sealed class OrderRow : IEntity;

    /// <summary>A record that reaches <see cref="IEntity"/> through <see cref="IEntityWithId{TId}"/>.</summary>
    public sealed record CustomerRecord(Guid Id) : IEntityWithId<Guid>;

    /// <summary>Reaches <see cref="IEntity"/> through <see cref="IEntityWithoutKey"/>.</summary>
    public sealed class ShipmentRow : IEntityWithoutKey;

    /// <summary>A generic type: reported by its full name, arity suffix included.</summary>
    public sealed class PagedRow<T> : IEntity;

    // Good names and non-entities — the base must leave each alone.

    /// <summary>Carries the suffix.</summary>
    public sealed class InvoiceEntity : IEntity;

    /// <summary>A generic type whose name carries the suffix before the arity.</summary>
    public sealed class TagEntity<T> : IEntity;

    /// <summary>Abstract, so only its concrete subtypes are checked.</summary>
    public abstract class AbstractRow : IEntity;

    /// <summary>Not an entity: implements no entity interface.</summary>
    public sealed class PlainRow;
}
