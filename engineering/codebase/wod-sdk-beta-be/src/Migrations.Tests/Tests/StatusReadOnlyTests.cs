using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>The read-only status verb leaves a fresh database untouched, like the level check.</summary>
[Collection(PostgresMigrationCollection.Name)]
public sealed class StatusReadOnlyTests(MigratorPostgresFixture fixture) : EngineTestBase(fixture)
{
    [Fact]
    public async Task GetStatus_ShouldNotCreateTheHistoryTable_OnAFreshDatabase()
    {
        Workspace.Write("001-items", "create table items(id integer primary key);", "drop table items;");
        await using var host = CreateDefaultHost();

        var status = (await host.Sets.GetRunner(MigrationConstants.DefaultSetName).GetStatusAsync()).ValueOrThrow();

        status.Applied.Should().BeEmpty();
        status.Pending.Select(migration => migration.Ordinal).Should().Equal(1);
        (await TableExistsAsync("public", "migration_history")).Should().BeFalse();
    }

    [Fact]
    public async Task GetStatus_ShouldNotCreateTheOwnedSchema_OnAFreshDatabase()
    {
        Workspace.Write("001-items", "create table {{schema}}.items(id integer primary key);", "drop table {{schema}}.items;");
        await using var host = CreateDefaultHost(configure: options =>
        {
            options.SchemaName = "status_probe";
            options.SchemaOwner = "module";
            options.OwnerInstance = "status-probe@test";
        });

        (await host.Sets.GetRunner(MigrationConstants.DefaultSetName).GetStatusAsync()).ValueOrThrow();

        (await ScalarAsync<bool>("select exists (select 1 from information_schema.schemata where schema_name = 'status_probe')")).Should().BeFalse();
    }
}
