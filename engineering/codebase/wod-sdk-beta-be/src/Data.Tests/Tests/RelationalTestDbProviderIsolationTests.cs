using System.Data;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Data;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Migrations.Bespoke;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;
using Xunit;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Verifies that database-provider selection belongs to each fixture instance.</summary>
public sealed class RelationalTestDbProviderIsolationTests
{
    [Fact]
    public async Task Fixtures_ShouldOwnIndependentProviderSelections()
    {
        await using var postgres = new ProviderTestDb(DatabaseProvider.Postgres);
        await using var sqlite = new ProviderTestDb(DatabaseProvider.Sqlite);

        postgres.Provider.Should().Be(DatabaseProvider.Postgres);
        sqlite.Provider.Should().Be(DatabaseProvider.Sqlite);
    }

    [Fact]
    public async Task DisposeAsync_ShouldReleaseTheSqliteConnection_AndTolerateASecondCall()
    {
        var db = new SqliteProbeTestDb();
        await db.InitializeAsync();
        await using var context = db.NewContext();
        var connection = context.Database.GetDbConnection(); // the fixture's own SQLite connection
        connection.State.Should().Be(ConnectionState.Open);

        await ((IAsyncDisposable)db).DisposeAsync();
        await db.DisposeAsync(); // xUnit calls the IAsyncLifetime teardown too

        connection.State.Should().Be(ConnectionState.Closed);
        var act = () => db.ConnectionString;
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void PostgresPersistence_ShouldResolveHostConfigurationWhenServicesBuild()
    {
        var configuration = new ConfigurationManager();
        configuration["DatabaseSettings:ConnectionString"] = "Host=before-host-hook";
        var services = new ServiceCollection();
        services.AddPostgresPersistence<DataTestDbContext>(configuration);
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["DatabaseSettings:ConnectionString"] = "Host=host-local"
        });

        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<DatabaseSettings>().ConnectionString.Should().Be("Host=host-local");
    }

    private sealed class ProviderTestDb(DatabaseProvider provider)
        : RelationalTestDb<DataTestDbContext>(provider)
    {
        protected override DataTestDbContext CreateContext(DbContextOptionsBuilder<DataTestDbContext> builder)
            => new(builder.Options);
    }

    private sealed class SqliteProbeContext(DbContextOptions<SqliteProbeContext> options) : DbContext(options);

    private sealed class SqliteProbeTestDb() : RelationalTestDb<SqliteProbeContext>(DatabaseProvider.Sqlite)
    {
        protected override SqliteProbeContext CreateContext(DbContextOptionsBuilder<SqliteProbeContext> builder)
            => new(builder.Options);
    }
}
