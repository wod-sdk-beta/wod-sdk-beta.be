using AwesomeAssertions;
using Dapper;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>A <c>-- @no-transaction</c> migration recovers cleanly: its rollback runs bare, and a failed concurrent index never counts as applied.</summary>
[Collection(PostgresMigrationCollection.Name)]
public sealed class BareMigrationRecoveryTests(MigratorPostgresFixture fixture) : EngineTestBase(fixture)
{
    private const string ItemsTable = "create table items(id integer primary key, code text);";

    [Fact]
    public async Task Rollback_ShouldRunABareMigrationsRollbackOutsideATransaction()
    {
        Workspace.Write("001-items", ItemsTable, "drop table items;");
        Workspace.Write("002-code-index",
            "-- @no-transaction\ncreate index concurrently if not exists ix_items_code on items (code);",
            "drop index concurrently if exists ix_items_code;");
        await using var host = CreateDefaultHost();
        (await Engine(host).ApplyAsync()).Exit.Should().Be(0);
        (await IndexIsValidAsync("ix_items_code")).Should().BeTrue();

        var result = await Engine(host).RollbackAsync(null, 1);

        result.Exit.Should().Be(0, because: result.Sets.Single().Message);
        (await IndexIsValidAsync("ix_items_code")).Should().BeNull();
        (await ScalarAsync<long>("select count(*) from public.migration_history")).Should().Be(1);
    }

    [Fact]
    public async Task Apply_ShouldDropTheInvalidIndexAFailedConcurrentBuildLeaves_SoTheNextRunBuildsItAgain()
    {
        Workspace.Write("001-items", ItemsTable + " insert into items values (1, 'a'), (2, 'a');", "drop table items;");
        await using (var first = CreateDefaultHost())
            (await Engine(first).ApplyAsync()).Exit.Should().Be(0);

        // A unique concurrent build over duplicate rows fails after Postgres has created the index entry, leaving it INVALID.
        Workspace.Write("002-code-unique",
            "-- @no-transaction\ncreate unique index concurrently if not exists ux_items_code on items (code);",
            "drop index concurrently if exists ux_items_code;");
        await using var host = CreateDefaultHost();
        (await Engine(host).ApplyAsync()).Exit.Should().Be(2);
        (await IndexIsValidAsync("ux_items_code")).Should().BeNull("the failed attempt must not leave an invalid index for IF NOT EXISTS to skip");

        await ExecuteAsync("update items set code = 'b' where id = 2");
        (await Engine(host).ApplyAsync()).Exit.Should().Be(0);

        (await IndexIsValidAsync("ux_items_code")).Should().BeTrue();
        (await ScalarAsync<long>("select count(*) from public.migration_history")).Should().Be(2);
    }

    [Fact]
    public async Task Apply_ShouldBuildAValidIndex_WhenALockTimeoutInterruptsTheConcurrentBuildAndTheRetrySucceeds()
    {
        Workspace.Write("001-items", ItemsTable, "drop table items;");
        await using (var first = CreateDefaultHost())
            (await Engine(first).ApplyAsync()).Exit.Should().Be(0);

        Workspace.Write("002-code-index",
            "-- @no-transaction\ncreate index concurrently if not exists ix_items_code on items (code);",
            "drop index concurrently if exists ix_items_code;");
        await using var host = CreateDefaultHost(configure: options =>
        {
            options.LockTimeout = TimeSpan.FromMilliseconds(200);
            options.LockAttempts = 12;
            options.LockRetryDelay = TimeSpan.FromMilliseconds(100);
        });

        // An open writer on the table makes the build wait for it, so every attempt times out until the writer ends.
        await using var writer = await OpenAsync("row-writer");
        var tx = await writer.BeginTransactionAsync();
        await writer.ExecuteAsync("insert into items values (100, 'held')", transaction: tx);
        var release = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(1200));
            await tx.RollbackAsync();
            await tx.DisposeAsync();
        });

        var result = await Engine(host).ApplyAsync();
        await release;

        result.Exit.Should().Be(0, because: result.Sets.Single().Message);
        (await IndexIsValidAsync("ix_items_code")).Should().BeTrue("a timed-out attempt must not be recorded over an invalid index");
        (await ScalarAsync<long>("select count(*) from public.migration_history")).Should().Be(2);
    }

    /// <summary>Reads whether an index is valid, or null when it does not exist.</summary>
    /// <param name="name">The index name.</param>
    private Task<bool?> IndexIsValidAsync(string name) => ScalarAsync<bool?>(
        "select i.indisvalid from pg_index i join pg_class c on c.oid = i.indexrelid where c.relname = @name", new { name });
}
