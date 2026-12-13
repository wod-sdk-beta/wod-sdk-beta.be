using System.Data.Common;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>A failed advisory unlock never returns a lock-holding connection to the pool: the connection is discarded, so its session lock dies with it.</summary>
[Collection(PostgresMigrationCollection.Name)]
public sealed class MigrationLockReleaseTests(MigratorPostgresFixture fixture) : EngineTestBase(fixture)
{
    [Fact]
    public async Task Apply_ShouldBreakTheLockConnection_WhenTheUnlockFails()
    {
        Workspace.Write("001-items", "create table items(id integer primary key);", "drop table items;");
        var dialect = new UnlockFailingDialect(new PostgresMigrationDialect());
        await using var host = CreateHost(services =>
        {
            services.AddDatabaseBespokeMigrations(Workspace.Root, options =>
            {
                options.Release = "0.5.0";
                options.LocalRun = false;
                options.AdvisoryLockWait = TimeSpan.FromSeconds(2);
            });
            services.AddSingleton<IMigrationDialect>(dialect);
        });

        var result = await host.Services.GetRequiredService<IMigrationRunnerService>().ApplyAsync("test");

        result.IsFailure(out var error, out _).Should().BeFalse(error?.Message);
        (await TableExistsAsync("public", "items")).Should().BeTrue();

        // The host and its pool stay alive, so a connection merely returned to the pool would sit there with its session; a discarded one ends.
        var sessions = await SessionsAsync(dialect.LockSessionPid);
        for (var attempt = 0; attempt < 100 && sessions > 0; attempt++)
        {
            await Task.Delay(50);
            sessions = await SessionsAsync(dialect.LockSessionPid);
        }

        sessions.Should().Be(0, "the connection whose unlock failed must be discarded, not pooled");

        // A lock still held shows on a new connection. A closed session frees its locks a moment
        // after the socket closes, so the probe waits for that and no longer.
        var held = await AdvisoryLocksAsync();
        for (var attempt = 0; attempt < 100 && held > 0; attempt++)
        {
            await Task.Delay(50);
            held = await AdvisoryLocksAsync();
        }

        held.Should().Be(0);
    }

    private async Task<long> SessionsAsync(int pid) =>
        await ScalarAsync<long>("select count(*) from pg_stat_activity where pid = @pid", new { pid });

    private async Task<long> AdvisoryLocksAsync() =>
        await ScalarAsync<long>("select count(*) from pg_locks where locktype = 'advisory'");

    /// <summary>Forwards every dialect call to the real dialect except the advisory unlock, which fails like a dead connection.</summary>
    /// <remarks>Written out member by member: a reflection proxy would run the interface defaults instead of the PostgreSQL overrides.</remarks>
    /// <param name="inner">The dialect every other call reaches.</param>
    private sealed class UnlockFailingDialect(IMigrationDialect inner) : IMigrationDialect
    {
        public MigrationCoordinationMode CoordinationMode => inner.CoordinationMode;

        public Task<bool> EnsureDatabaseExistsAsync(string connectionString, CancellationToken ct = default) => inner.EnsureDatabaseExistsAsync(connectionString, ct);

        /// <summary>Gets the backend process id of the session that took the lock.</summary>
        public int LockSessionPid { get; private set; }

        public Task<bool> TryAcquireLockAsync(DbConnection connection, MigrationLockKey key, CancellationToken ct = default)
        {
            if (connection is NpgsqlConnection npgsql)
                LockSessionPid = npgsql.ProcessID;

            return inner.TryAcquireLockAsync(connection, key, ct);
        }

        public Task ReleaseLockAsync(DbConnection connection, MigrationLockKey key, CancellationToken ct = default) => throw new NpgsqlException("the unlock failed");

        public void DiscardConnection(DbConnection connection) => inner.DiscardConnection(connection);

        public Task EnsureHistoryTableAsync(DbConnection connection, DbTransaction? transaction, string schemaName, string tableName, CancellationToken ct = default) =>
            inner.EnsureHistoryTableAsync(connection, transaction, schemaName, tableName, ct);

        public Task EnsureEventsTableAsync(DbConnection connection, DbTransaction? transaction, string schemaName, string tableName, CancellationToken ct = default) =>
            inner.EnsureEventsTableAsync(connection, transaction, schemaName, tableName, ct);

        public Task EnsureSeedHistoryTableAsync(DbConnection connection, DbTransaction? transaction, string schemaName, string tableName, CancellationToken ct = default) =>
            inner.EnsureSeedHistoryTableAsync(connection, transaction, schemaName, tableName, ct);

        public Task RenameTableAsync(DbConnection connection, DbTransaction? transaction, string schemaName, string fromTable, string toTable, CancellationToken ct = default) =>
            inner.RenameTableAsync(connection, transaction, schemaName, fromTable, toTable, ct);

        public string QualifyHistoryTable(string schemaName, string tableName) => inner.QualifyHistoryTable(schemaName, tableName);

        public string QuoteIdentifier(string identifier) => inner.QuoteIdentifier(identifier);

        public string CastParameter(string parameter, string? columnType) => inner.CastParameter(parameter, columnType);

        public Task EnsureSchemaAsync(DbConnection connection, DbTransaction? transaction, string schemaName, CancellationToken ct = default) =>
            inner.EnsureSchemaAsync(connection, transaction, schemaName, ct);

        public Task<bool> TableExistsAsync(DbConnection connection, DbTransaction? transaction, string schemaName, string tableName, CancellationToken ct = default) =>
            inner.TableExistsAsync(connection, transaction, schemaName, tableName, ct);

        public Task<IReadOnlyDictionary<string, string>> GetColumnTypesAsync(DbConnection connection, DbTransaction? transaction, string schemaName, string tableName, CancellationToken ct = default) =>
            inner.GetColumnTypesAsync(connection, transaction, schemaName, tableName, ct);

        public Task<IReadOnlyList<string>> FindTableSchemasAsync(DbConnection connection, DbTransaction? transaction, string tableName, CancellationToken ct = default) =>
            inner.FindTableSchemasAsync(connection, transaction, tableName, ct);

        public Task<IReadOnlySet<string>?> GetInstalledExtensionsAsync(DbConnection connection, CancellationToken ct = default) => inner.GetInstalledExtensionsAsync(connection, ct);

        public Task SetLockTimeoutAsync(DbConnection connection, DbTransaction? transaction, TimeSpan timeout, CancellationToken ct = default) =>
            inner.SetLockTimeoutAsync(connection, transaction, timeout, ct);

        public Task ResetLockTimeoutAsync(DbConnection connection, CancellationToken ct = default) => inner.ResetLockTimeoutAsync(connection, ct);

        public Task<IReadOnlyList<MigrationInvalidIndex>> FindInvalidIndexesAsync(DbConnection connection, CancellationToken ct = default) => inner.FindInvalidIndexesAsync(connection, ct);

        public Task DropInvalidIndexAsync(DbConnection connection, MigrationInvalidIndex index, CancellationToken ct = default) => inner.DropInvalidIndexAsync(connection, index, ct);

        public bool IsLockNotAvailable(DbException exception) => inner.IsLockNotAvailable(exception);

        public Task<IReadOnlyList<MigrationLockHolder>> GetLockHoldersAsync(DbConnection connection, IReadOnlyList<MigrationLockKey> keys, CancellationToken ct = default) =>
            inner.GetLockHoldersAsync(connection, keys, ct);

        public Task<bool> TerminateSessionAsync(DbConnection connection, int pid, CancellationToken ct = default) => inner.TerminateSessionAsync(connection, pid, ct);

        public string SubstituteSchema(string sql, string schemaName) => inner.SubstituteSchema(sql, schemaName);

        public string SubstituteSetSchema(string sql, string placeholder, string schemaName) => inner.SubstituteSetSchema(sql, placeholder, schemaName);
    }
}
