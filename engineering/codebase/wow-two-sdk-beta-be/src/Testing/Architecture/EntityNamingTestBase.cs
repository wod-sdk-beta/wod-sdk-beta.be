using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using WoW.Two.Sdk.Beta.Be.Data.Abstractions;
using Xunit;

namespace WoW.Two.Sdk.Beta.Be.Testing.Architecture;

/// <summary>
/// Architecture test base that fails when an entity type does not end with <c>Entity</c> — the
/// <c>*Entity</c>, singular rule of the entity convention (§ Type name).
/// </summary>
/// <remarks>
/// Finds entities by what they are — a non-abstract class, record or struct that implements <see cref="IEntity"/>
/// directly or through <see cref="IEntityWithId{TId}"/> and the other entity traits — never by folder.
/// Adopt it with one small subclass that names the assemblies:
/// <code>
/// public sealed class EntityNamingTests : EntityNamingTestBase
/// {
///     protected override IEnumerable&lt;Assembly&gt; Assemblies => [typeof(OrderEntity).Assembly];
/// }
/// </code>
/// To check the entities an EF model maps instead, use <c>MappedEntityNamingTestBase</c> in the Testing.Data package.
/// </remarks>
public abstract class EntityNamingTestBase
{
    private const string Suffix = "Entity";

    /// <summary>Gets the assemblies whose entity types must carry the suffix.</summary>
    /// <remarks>Must name at least one assembly; an empty list fails the test instead of passing on nothing.</remarks>
    protected abstract IEnumerable<Assembly> Assemblies { get; }

    /// <summary>Gets the full type names (<see cref="Type.FullName"/>) this repo exempts from the rule; empty by default.</summary>
    /// <remarks>Override with a set whose entries each carry their reason in a comment beside them — an exemption is never a silent filter.</remarks>
    protected virtual IReadOnlySet<string> Exemptions => FrozenSet<string>.Empty;

    /// <summary>Fails listing every entity type whose name does not end with <c>Entity</c>.</summary>
    [Fact]
    [SuppressMessage("Naming", "CA1707:Identifiers should not contain underscores", Justification = "Test names follow {Subject}_Should{Expectation}_When{Condition}.")]
    public void Entities_ShouldEndWithEntity()
    {
        var assemblies = Assemblies.ToList();
        Assert.True(assemblies.Count > 0, $"{GetType().Name}.{nameof(Assemblies)} names no assembly, so the rule would pass on nothing.");

        var exemptions = Exemptions;
        var offenders = assemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => !type.IsAbstract && typeof(IEntity).IsAssignableFrom(type))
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
            $"{offenders.Count} entity type(s) implementing {nameof(IEntity)} must end with '{Suffix}':{Environment.NewLine}"
            + string.Join(Environment.NewLine, offenders.Select(name => $"  - {name}"))
            + $"{Environment.NewLine}Rename them, or exempt a type by full name in {nameof(Exemptions)} with its reason beside it.");
    }

    private static string NameWithoutArity(Type type)
    {
        var arityStart = type.Name.IndexOf('`', StringComparison.Ordinal);
        return arityStart < 0 ? type.Name : type.Name[..arityStart];
    }

    private static string FullName(Type type) => type.FullName ?? type.Name;
}
