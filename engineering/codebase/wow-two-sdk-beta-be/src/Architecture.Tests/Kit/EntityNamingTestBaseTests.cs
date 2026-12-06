using System.Reflection;
using AwesomeAssertions;
using WoW.Two.Sdk.Beta.Be.Testing.Architecture;
using Xunit.Sdk;

namespace WoW.Two.Sdk.Beta.Be.Architecture.Tests.Kit;

/// <summary>Self-tests of <see cref="EntityNamingTestBase"/> against the fixture assembly.</summary>
public sealed class EntityNamingTestBaseTests
{
    private const string OrderRow = EntityNamingFixtures.Prefix + nameof(EntityNamingFixtures.OrderRow);
    private const string CustomerRecord = EntityNamingFixtures.Prefix + nameof(EntityNamingFixtures.CustomerRecord);
    private const string ShipmentRow = EntityNamingFixtures.Prefix + nameof(EntityNamingFixtures.ShipmentRow);
    private const string PagedRow = EntityNamingFixtures.Prefix + "PagedRow`1";

    [Fact]
    public void Entities_ShouldReportEveryOffender_WhenTypesLackTheSuffix()
    {
        var offenders = OffendersOf(new FixtureNaming());

        // Exactly the four bad names: the suffixed, abstract and non-entity fixtures are left alone,
        // and the generic TagEntity<T> passes because the arity suffix is not part of the name.
        offenders.Should().BeEquivalentTo(OrderRow, CustomerRecord, ShipmentRow, PagedRow);
    }

    [Fact]
    public void Entities_ShouldPass_WhenEveryOffenderIsExempt()
    {
        var sut = new FixtureNaming(OrderRow, CustomerRecord, ShipmentRow, PagedRow);

        sut.Entities_ShouldEndWithEntity();
    }

    [Fact]
    public void Entities_ShouldReportTheRest_WhenOnlySomeOffendersAreExempt()
    {
        var offenders = OffendersOf(new FixtureNaming(OrderRow, PagedRow));

        offenders.Should().BeEquivalentTo(CustomerRecord, ShipmentRow);
    }

    [Fact]
    public void Entities_ShouldFail_WhenNoAssemblyIsNamed()
    {
        var sut = new FixtureNaming { NamedAssemblies = [] };

        var act = sut.Entities_ShouldEndWithEntity;

        act.Should().Throw<XunitException>().WithMessage("*names no assembly*");
    }

    private static List<string> OffendersOf(EntityNamingTestBase sut)
    {
        var act = sut.Entities_ShouldEndWithEntity;

        var message = act.Should().Throw<XunitException>().Which.Message;

        // The message lists one "  - {full name}" line per offender; keep this fixture's own.
        return message
            .Split(Environment.NewLine)
            .Where(line => line.StartsWith("  - ", StringComparison.Ordinal))
            .Select(line => line[4..])
            .Where(name => name.StartsWith(EntityNamingFixtures.Prefix, StringComparison.Ordinal))
            .ToList();
    }

    private sealed class FixtureNaming(params string[] exempt) : EntityNamingTestBase
    {
        public Assembly[] NamedAssemblies { get; init; } = [typeof(EntityNamingFixtures).Assembly];

        protected override IEnumerable<Assembly> Assemblies => NamedAssemblies;

        protected override IReadOnlySet<string> Exemptions { get; } = exempt.ToHashSet();
    }
}
