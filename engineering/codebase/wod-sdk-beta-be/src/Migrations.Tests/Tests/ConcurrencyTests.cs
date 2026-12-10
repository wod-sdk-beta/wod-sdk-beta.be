using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>Verifies SQLite's explicit single-applicant coordination boundary.</summary>
public sealed class ConcurrencyTests : SqliteMigratorTestBase
{
    [Fact]
    public async Task SqliteDialect_ShouldRequireDeploymentOwnedSingleApplicantCoordination()
    {
        await using var migrator = CreateMigrator();

        migrator.CoordinationMode.Should().Be(MigrationCoordinationMode.SingleApplicantRequired);
    }
}
