using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.Sessions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>A range create stores every row, whatever number of statements the batch needs.</summary>
[Collection(DataTestCollection.Name)]
public sealed class DapperCreateRangeTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task CreateRangeAsync_ShouldInsertEveryRow_AcrossAChunkBoundary()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = new DapperRepository<CountedWidget, Guid>(new DataSourceConnectionFactory(source), TestValidators.Accepting<CountedWidget>());
        var rows = Enumerable.Range(0, 1001)
            .Select(index => new CountedWidget { Id = Guid.NewGuid(), Name = $"row-{index}", Counter = index % 2 == 0 ? null : index })
            .ToList();

        var result = await repository.CreateRangeAsync(rows);

        Assert.True(result.IsSuccess);
        Assert.Equal(1001, await repository.CountAsync());
        var all = await repository.GetAllAsync();
        Assert.Equal(rows.Select(row => row.Id).Order(), all.Select(row => row.Id).Order());
        Assert.Equal(
            rows.OrderBy(row => row.Id).Select(row => (row.Name, row.Counter)),
            all.OrderBy(row => row.Id).Select(row => (row.Name, row.Counter)));
    }

    [Fact]
    public async Task CreateRangeAsync_ShouldBindUnsignedColumnsAsSignedValues()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = new DapperRepository<VersionedWidget, Guid>(new DataSourceConnectionFactory(source), TestValidators.Accepting<VersionedWidget>());
        var rows = new[]
        {
            new VersionedWidget { Id = Guid.NewGuid(), Name = "above-int", Version = 4_000_000_000u },
            new VersionedWidget { Id = Guid.NewGuid(), Name = "small", Version = 7u },
        };

        var result = await repository.CreateRangeAsync(rows);

        Assert.True(result.IsSuccess);
        var all = await repository.GetAllAsync();
        Assert.Equal(
            rows.OrderBy(row => row.Id).Select(row => (row.Name, row.Version)),
            all.OrderBy(row => row.Id).Select(row => (row.Name, row.Version)));
    }

    [Fact]
    public async Task InsertRange_ShouldLeaveNoRows_WhenALaterBatchFails()
    {
        await using var provider = BuildWithSession();
        await using var scope = provider.CreateAsyncScope();
        _ = scope.ServiceProvider.GetRequiredService<DataTestDbContext>();
        var session = scope.ServiceProvider.GetRequiredService<IDataSession>();
        var repository = scope.ServiceProvider.GetRequiredService<IRepository<CountedWidget, Guid>>();
        var rows = Enumerable.Range(0, 1001)
            .Select(index => new CountedWidget { Id = Guid.NewGuid(), Name = $"row-{index}", Counter = index })
            .ToList();
        rows[1000].Id = rows[0].Id;   // the second statement repeats a key the first one inserted

        await using (await session.BeginAsync())
        {
            var failure = await Assert.ThrowsAsync<PostgresException>(() => repository.CreateRangeAsync(rows));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, failure.SqlState);
        }   // the unit ends without a commit: the caller owns the atomicity, so the first 1,000 rows go with it

        Assert.Equal(DataSessionState.RolledBack, session.State);
        await using var check = TestDb.NewContext();
        Assert.Equal(0, await check.Set<CountedWidget>().CountAsync());
    }

    private ServiceProvider BuildWithSession()
    {
        var services = new ServiceCollection();
        services.AddDbContext<DataTestDbContext>(TestDb.ApplyProvider);
        services.AddSingleton(_ => NpgsqlDataSource.Create(TestDb.ConnectionString));
        services.AddSingleton<IDbConnectionFactory>(provider =>
            new DataSourceConnectionFactory(provider.GetRequiredService<NpgsqlDataSource>()));
        services.AddDataSession<DataTestDbContext>();
        services.AddSingleton(TestValidators.Accepting<CountedWidget>());
        services.AddDapperRepository<CountedWidget, Guid>();
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = false });
    }
}
