using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using WoW.Two.Sdk.Beta.Be.Testing.Data.Architecture;
using Xunit.Sdk;

namespace WoW.Two.Sdk.Beta.Be.Architecture.Tests.Kit;

/// <summary>Self-tests of <see cref="MappedEntityNamingTestBase"/> against an EF model with badly named entities.</summary>
public sealed class MappedEntityNamingTestBaseTests
{
    private const string OrderRow = MappedEntityFixtures.Prefix + nameof(MappedEntityFixtures.OrderRow);
    private const string ShipmentRow = MappedEntityFixtures.Prefix + nameof(MappedEntityFixtures.ShipmentRow);

    [Fact]
    public void MappedEntities_ShouldReportEveryOffender_WhenMappedTypesLackTheSuffix()
    {
        var offenders = OffendersOf(new FixtureMappedNaming());

        // Exactly the two bad names: the owned AddressRow, the shared-type "OrderTags" join and the suffixed
        // TagEntity are left alone.
        offenders.Should().BeEquivalentTo(OrderRow, ShipmentRow);
    }

    [Fact]
    public void MappedEntities_ShouldPassWithoutConnecting_WhenEveryOffenderIsExempt()
    {
        var sut = new FixtureMappedNaming(OrderRow, ShipmentRow);

        // The provider points at 127.0.0.1:1; building the model must not dial it, or this throws.
        sut.MappedEntities_ShouldEndWithEntity();
    }

    [Fact]
    public void MappedEntities_ShouldReportTheRest_WhenOnlySomeOffendersAreExempt()
    {
        var offenders = OffendersOf(new FixtureMappedNaming(OrderRow));

        offenders.Should().BeEquivalentTo(ShipmentRow);
    }

    private static List<string> OffendersOf(MappedEntityNamingTestBase sut)
    {
        var act = sut.MappedEntities_ShouldEndWithEntity;

        var message = act.Should().Throw<XunitException>().Which.Message;

        // The message lists one "  - {full name}" line per offender.
        return message
            .Split(Environment.NewLine)
            .Where(line => line.StartsWith("  - ", StringComparison.Ordinal))
            .Select(line => line[4..])
            .ToList();
    }

    private sealed class FixtureMappedNaming(params string[] exempt) : MappedEntityNamingTestBase
    {
        protected override DbContext CreateContext() => new MappedEntityFixtures.FixtureContext(MappedEntityFixtures.FixtureContext.NoHostOptions());

        protected override IReadOnlySet<string> Exemptions { get; } = exempt.ToHashSet();
    }
}
