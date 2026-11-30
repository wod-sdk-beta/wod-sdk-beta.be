using AwesomeAssertions;
using Dapper;
using WoW.Two.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoW.Two.Sdk.Beta.Be.Foundation.Errors;
using WoW.Two.Sdk.Beta.Be.Foundation.Results;
using WoW.Two.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoW.Two.Sdk.Beta.Be.Testing.Data.Migrations;

namespace WoW.Two.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>A set renamed from <c>harvest</c> to <c>scfd</c> moves its history, events, seed journal and owner marker on its first locked run.</summary>
[Collection(PostgresMigrationCollection.Name)]
public sealed class MigrationSetRenameTests(MigratorPostgresFixture fixture) : MigratorTestBase(fixture)
{
    private const string Schema = "scfd";
    private const string Former = "harvest";
    private const string Current = "scfd";

    [Fact]
    public async Task ApplyPending_ShouldStartUnderTheNewName_WhenTheDatabaseIsFresh()
    {
        Workspace.Write("001-runs", "create table {{schema}}.runs(id integer primary key);", "drop table {{schema}}.runs;");

        await using var host = RenamedHost();
        (await host.Sets.GetRunner(Current).ApplyPendingAsync("deploy")).ValueOrThrow().Should().Equal("001-runs");

        (await host.ReadHistoryAsync($"{Schema}.scfd_migration_history")).Should().Equal("001-runs");
        (await host.HasTableAsync(Schema, "scfd_migration_history_events")).Should().BeFalse("a fresh set has nothing to move");
        (await NamesHoldingAsync(host, Former)).Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyPending_ShouldMoveTheFormerHistory_AndApplyOnlyWhatIsNew()
    {
        await ApplyUnderFormerNameAsync();
        Workspace.Write("002-posts", "create table {{schema}}.posts(id integer primary key);", "drop table {{schema}}.posts;");

        await using var host = RenamedHost();
        (await host.Sets.GetRunner(Current).ApplyPendingAsync("deploy")).ValueOrThrow().Should().Equal("002-posts");

        (await host.ReadHistoryAsync($"{Schema}.scfd_migration_history")).Should().Equal("001-runs", "002-posts");
        (await host.HasTableAsync(Schema, "scfd_seed_history")).Should().BeTrue();
        (await ReadVerbsAsync(host)).Should().Equal(MigrationEventVerbs.Repair, MigrationEventVerbs.Rename);
        (await host.ReadOwnersAsync($"{Schema}.{MigrationConstants.SchemaOwnerTableName}")).Should().ContainSingle()
            .Which.SetName.Should().Be(Current);
        (await NamesHoldingAsync(host, Former)).Should().BeEmpty("the tables, constraints, indexes and sequence all take the new name");
    }

    [Fact]
    public async Task ApplyPending_ShouldRefuse_WhenBothNamesHoldHistory()
    {
        await ApplyUnderFormerNameAsync();
        await using var host = RenamedHost();
        await using (var connection = await host.OpenConnectionAsync())
            await host.Sets.GetDialect(Current).EnsureHistoryTableAsync(connection, null, Schema, "scfd_migration_history");

        var result = await host.Sets.GetRunner(Current).ApplyPendingAsync("deploy");

        result.IsFailure(out var error, out _).Should().BeTrue();
        error!.Type.Should().Be(AppErrorType.Conflict);
        error.Message.Should().Contain("scfd_migration_history").And.Contain("harvest_migration_history").And.Contain("'harvest'");
        (await host.ReadHistoryAsync($"{Schema}.harvest_migration_history")).Should().Equal("001-runs");
    }

    [Fact]
    public async Task ApplyPending_ShouldChangeNothing_WhenRunAgainAfterTheMove()
    {
        await ApplyUnderFormerNameAsync();

        await using var host = RenamedHost();
        var runner = host.Sets.GetRunner(Current);
        (await runner.ApplyPendingAsync("deploy")).ValueOrThrow().Should().BeEmpty();
        (await runner.ApplyPendingAsync("deploy")).ValueOrThrow().Should().BeEmpty();

        (await ReadVerbsAsync(host)).Should().Equal(MigrationEventVerbs.Repair, MigrationEventVerbs.Rename);
        (await host.ReadHistoryAsync($"{Schema}.scfd_migration_history")).Should().Equal("001-runs");
    }

    [Fact]
    public async Task DryRun_ShouldLeaveTheFormerTablesInPlace()
    {
        await ApplyUnderFormerNameAsync();
        Workspace.Write("002-posts", "create table {{schema}}.posts(id integer primary key);", "drop table {{schema}}.posts;");

        await using var host = RenamedHost();
        (await host.Sets.GetRunner(Current).DryRunPendingAsync()).ValueOrThrow().Passed.Should().BeTrue();

        (await host.HasTableAsync(Schema, "harvest_migration_history")).Should().BeTrue();
        (await host.HasTableAsync(Schema, "scfd_migration_history")).Should().BeFalse();
    }

    [Fact]
    public async Task SetsJson_ShouldReportTheFormerNames()
    {
        Workspace.Write("001-runs", "create table {{schema}}.runs(id integer primary key);", "drop table {{schema}}.runs;");
        await using var host = RenamedHost();

        var sets = await MigrateTree.RunAsync(host.Services, "sets", "--json");

        sets.Exit.Should().Be(0, sets.ToString());
        sets.Output.Should().Contain("\"renamedFrom\":[\"harvest\"]");
    }

    [Fact]
    public async Task Registry_ShouldRefuse_WhenTheFormerNameIsStillRegistered()
    {
        await using var host = MigrationSetHost.Postgres(Fixture.ConnectionString, services =>
        {
            services.AddDatabaseBespokeMigrationSet(Former, Workspace.Root, options => options.SchemaName = "legacy");
            services.AddDatabaseBespokeMigrationSet(Current, Workspace.Root, options => options.RenamedFrom(Former));
        });

        var resolve = () => host.Sets;

        resolve.Should().Throw<InvalidOperationException>().WithMessage("*renamed from 'harvest'*");
    }

    /// <summary>Applies 001 under the former name and gives it a seed journal and one event, as a running product would have.</summary>
    private async Task ApplyUnderFormerNameAsync()
    {
        Workspace.Write("001-runs", "create table {{schema}}.runs(id integer primary key);", "drop table {{schema}}.runs;");

        await using var host = Host(Former);
        (await host.Sets.GetRunner(Former).ApplyPendingAsync("deploy")).ValueOrThrow().Should().Equal("001-runs");

        await using var connection = await host.OpenConnectionAsync();
        var dialect = host.Sets.GetDialect(Former);
        await dialect.EnsureSeedHistoryTableAsync(connection, null, Schema, "harvest_seed_history");
        await dialect.EnsureEventsTableAsync(connection, null, Schema, "harvest_migration_history_events");
        await connection.ExecuteAsync(
            $"insert into {Schema}.harvest_migration_history_events (verb, ordinals, recorded_by, recorded_at) values ('repair', '001', 'test', now())");
    }

    private MigrationSetHost RenamedHost() => Host(Current, options => options.RenamedFrom(Former));

    private MigrationSetHost Host(string set, Action<MigrationOptions>? configure = null) =>
        MigrationSetHost.Postgres(Fixture.ConnectionString, services =>
            services.AddDatabaseBespokeMigrationSet(set, Workspace.Root, options =>
            {
                options.SchemaName = Schema;
                options.SchemaOwner = "service";
                options.OwnerInstance = "scfd@test";
                configure?.Invoke(options);
            }));

    private static async Task<IReadOnlyList<string>> ReadVerbsAsync(MigrationSetHost host)
    {
        await using var connection = await host.OpenConnectionAsync();
        return (await connection.QueryAsync<string>($"select verb from {Schema}.scfd_migration_history_events order by id")).ToList();
    }

    /// <summary>Lists every relation and constraint in the schema whose name holds <paramref name="fragment"/>.</summary>
    private static async Task<IReadOnlyList<string>> NamesHoldingAsync(MigrationSetHost host, string fragment)
    {
        await using var connection = await host.OpenConnectionAsync();
        return (await connection.QueryAsync<string>(
            """
            select c.relname::text from pg_catalog.pg_class c join pg_catalog.pg_namespace n on n.oid = c.relnamespace
            where n.nspname = @schema and strpos(c.relname, @fragment) > 0
            union all
            select c.conname::text from pg_catalog.pg_constraint c join pg_catalog.pg_namespace n on n.oid = c.connamespace
            where n.nspname = @schema and strpos(c.conname, @fragment) > 0
            """,
            new { schema = Schema, fragment })).ToList();
    }
}
