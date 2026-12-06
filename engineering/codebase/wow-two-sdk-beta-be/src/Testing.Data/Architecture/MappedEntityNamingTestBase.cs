using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace WoW.Two.Sdk.Beta.Be.Testing.Data.Architecture;

/// <summary>
/// Architecture test base that fails when an entity type an EF model maps does not end with <c>Entity</c> — the
/// <c>*Entity</c>, singular rule of the entity convention (§ Type name), checked on what the context maps rather than
/// on what implements <c>IEntity</c>.
/// </summary>
/// <remarks>
/// Checks every entity type in <c>context.Model</c> except owned types, shared-type entity types (many-to-many join
/// entities and other <c>Dictionary&lt;string, object&gt;</c> property bags) and any type with no CLR type named in code.
/// Building the model never opens a connection, so a subclass passes provider options with any well-formed connection
/// string — the host need not exist:
/// <code>
/// public sealed class MappedEntityNamingTests : MappedEntityNamingTestBase
/// {
///     protected override DbContext CreateContext() =>
///         new OrderDbContext(new DbContextOptionsBuilder&lt;OrderDbContext&gt;()
///             .UseNpgsql("Host=unused;Database=unused")
///             .Options);
/// }
/// </code>
/// </remarks>
public abstract class MappedEntityNamingTestBase
{
    private const string Suffix = "Entity";

    /// <summary>Creates the context whose model is checked; the test disposes it.</summary>
    /// <returns>A context configured with a provider and a connection string, never connected.</returns>
    protected abstract DbContext CreateContext();

    /// <summary>Gets the full type names (<see cref="Type.FullName"/>) this repo exempts from the rule; empty by default.</summary>
    /// <remarks>Override with a set whose entries each carry their reason in a comment beside them — an exemption is never a silent filter.</remarks>
    protected virtual IReadOnlySet<string> Exemptions => FrozenSet<string>.Empty;

    /// <summary>Fails listing every mapped entity type whose name does not end with <c>Entity</c>.</summary>
    [Fact]
    [SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names follow {Subject}_Should{Expectation}_When{Condition}.")]
    public void MappedEntities_ShouldEndWithEntity()
    {
        using var context = CreateContext();

        var exemptions = Exemptions;
        var offenders = context.Model.GetEntityTypes()
            .Where(IsNamedInCode)
            .Select(entityType => entityType.ClrType)
            .Where(type => !NameWithoutArity(type).EndsWith(Suffix, StringComparison.Ordinal))
            .Select(FullName)
            .Where(name => !exemptions.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        if (offenders.Count == 0)
        {
            return;
        }

        Assert.Fail(
            $"{offenders.Count} mapped entity type(s) in {context.GetType().Name} must end with '{Suffix}':{Environment.NewLine}"
            + string.Join(Environment.NewLine, offenders.Select(name => $"  - {name}"))
            + $"{Environment.NewLine}Rename them, or exempt a type by full name in {nameof(Exemptions)} with its reason beside it.");
    }

    // A type is named in code when the model maps its own CLR type: not owned by another entity, not a shared-type
    // entity (its name is a model string, not a CLR name) and not a property bag.
    private static bool IsNamedInCode(IEntityType entityType) =>
        !entityType.IsOwned() && !entityType.HasSharedClrType && !entityType.IsPropertyBag;

    private static string NameWithoutArity(Type type)
    {
        var arityStart = type.Name.IndexOf('`', StringComparison.Ordinal);
        return arityStart < 0 ? type.Name : type.Name[..arityStart];
    }

    private static string FullName(Type type) => type.FullName ?? type.Name;
}
