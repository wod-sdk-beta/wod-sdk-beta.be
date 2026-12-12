using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>
/// Rollback: <c>RollbackAsync()</c> runs the latest migration's Rollback.sql and removes its history row. It carries no
/// <c>AllowRollback</c> gate, like every operator verb: the command layer's <c>--confirm</c> is the guard.
/// </summary>
public sealed class RollbackTests : SqliteMigratorTestBase
{
    [Fact]
    public async Task Rollback_ShouldRemoveLatestHistoryRowAndRunRollbackSql_WithoutAnyHostFlag()
    {
        Workspace.Write("001-baseline",
            applySql: "create table t1(id int primary key);",
            rollbackSql: "drop table t1;");
        Workspace.Write("002-second",
            applySql: "create table t2(id int primary key);",
            rollbackSql: "drop table t2;");

        await using var migrator = CreateMigrator();
        (await migrator.Runner.ApplyPendingAsync("test", CancellationToken.None)).ValueOrThrow();

        // Roll back the latest (002) only.
        (await migrator.Runner.RollbackAsync(targetOrdinal: null, CancellationToken.None)).ValueOrThrow();

        // 002's Rollback.sql ran (t2 dropped) and its history row is gone; 001 untouched.
        (await migrator.HasTableAsync("t2")).Should().BeFalse();
        (await migrator.HasTableAsync("t1")).Should().BeTrue();
        (await migrator.ReadHistoryAsync()).Select(h => h.Ordinal).Should().Equal(1);

        // 002 is pending again — rollback returned it to the source-but-not-applied state.
        var status = (await migrator.Runner.GetStatusAsync(CancellationToken.None)).ValueOrThrow();
        status.Applied.Select(a => a.Ordinal).Should().Equal(1);
        status.Pending.Select(p => p.Ordinal).Should().Equal(2);
    }
}
