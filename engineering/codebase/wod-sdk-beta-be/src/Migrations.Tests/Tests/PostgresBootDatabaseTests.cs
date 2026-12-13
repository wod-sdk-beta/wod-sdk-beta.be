using AwesomeAssertions;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Migrations.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.Migrations;

namespace WoD.Sdk.Beta.Be.Migrations.Tests.Tests;

/// <summary>The boot's <c>CREATE DATABASE</c> quotes the name it creates and survives a peer that created it first.</summary>
[Collection(PostgresMigrationCollection.Name)]
public sealed class PostgresBootDatabaseTests(MigratorPostgresFixture fixture) : EngineTestBase(fixture)
{
    [Fact]
    public async Task CreateDatabase_ShouldQuoteANameWithAnEmbeddedQuote()
    {
        var name = $"wod\"q_{Guid.NewGuid():N}";
        var connectionString = new NpgsqlConnectionStringBuilder(Fixture.ConnectionString) { Database = name }.ConnectionString;
        try
        {
            (await new PostgresMigrationDialect().EnsureDatabaseExistsAsync(connectionString)).Should().BeTrue();
            (await ScalarAsync<bool>("select exists (select 1 from pg_database where datname = @name)", new { name })).Should().BeTrue();
        }
        finally
        {
            await ExecuteAsync($"drop database if exists \"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\" with (force)");
        }
    }

    [Fact]
    public async Task CreateDatabase_ShouldTreatAnExistingDatabaseAsCreated()
    {
        // A peer that boots at the same time passes the existence check too, then loses the create: 42P04 must not escape.
        var name = $"wod_exists_{Guid.NewGuid():N}";
        await ExecuteAsync($"create database \"{name}\"");
        try
        {
            await using var maintenance = await OpenAsync();

            (await PostgresMigrationDialect.CreateDatabaseAsync(maintenance, name, CancellationToken.None)).Should().BeTrue();
            (await ScalarAsync<bool>("select exists (select 1 from pg_database where datname = @name)", new { name })).Should().BeTrue();
        }
        finally
        {
            await ExecuteAsync($"drop database if exists \"{name}\" with (force)");
        }
    }

    [Fact]
    public async Task CreateDatabase_ShouldSurviveAConcurrentCreate()
    {
        // Peers that boot together all create at once: the losers raise 23505 on pg_database_datname_index, not 42P04.
        const int peers = 8;
        var names = Enumerable.Range(0, 3).Select(_ => $"wod_race_{Guid.NewGuid():N}").ToList();
        try
        {
            foreach (var name in names)
            {
                var connections = new List<NpgsqlConnection>();
                try
                {
                    for (var peer = 0; peer < peers; peer++)
                        connections.Add(await OpenAsync());

                    var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var creates = connections.Select(async connection =>
                    {
                        await gate.Task;
                        return await PostgresMigrationDialect.CreateDatabaseAsync(connection, name, CancellationToken.None);
                    }).ToList();
                    gate.SetResult();

                    (await Task.WhenAll(creates)).Should().OnlyContain(created => created);
                    (await ScalarAsync<bool>("select exists (select 1 from pg_database where datname = @name)", new { name })).Should().BeTrue();
                }
                finally
                {
                    foreach (var connection in connections)
                        await connection.DisposeAsync();
                }
            }
        }
        finally
        {
            foreach (var name in names)
                await ExecuteAsync($"drop database if exists \"{name}\" with (force)");
        }
    }

    [Fact]
    public async Task CreateDatabase_ShouldRethrow_OtherPostgresErrors()
    {
        // An empty identifier is a syntax error (42601), not a duplicate: only the peer-created cases count as created.
        await using var maintenance = await OpenAsync();

        var thrown = await FluentActions.Awaiting(() => PostgresMigrationDialect.CreateDatabaseAsync(maintenance, string.Empty, CancellationToken.None))
            .Should().ThrowAsync<PostgresException>();

        thrown.Which.SqlState.Should().Be(PostgresErrorCodes.SyntaxError);
    }
}
