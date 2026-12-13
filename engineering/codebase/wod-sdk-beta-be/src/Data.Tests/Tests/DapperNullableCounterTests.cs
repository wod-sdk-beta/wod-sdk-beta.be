using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.Specs;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>A counter token may be a nullable integer: the update checks it, increments it and writes the new value back in the property's own type.</summary>
[Collection(DataTestCollection.Name)]
public sealed class DapperNullableCounterTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    private static readonly EntitySpecRegistry Specs = new EntitySpecRegistry().Add<CountedWidget>(builder =>
    {
        builder.ToTable(CountedWidget.TableName);
        builder.HasConcurrencyToken(widget => widget.Counter, ConcurrencyTokenKind.Counter);
    });

    [Fact]
    public async Task UpdateAsync_ShouldIncrementANullableCounterToken()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = new DapperRepository<CountedWidget, Guid>(
            new DataSourceConnectionFactory(source), TestValidators.Accepting<CountedWidget>(), new SqlNamingOptions(), specs: Specs);
        var row = new CountedWidget { Id = Guid.NewGuid(), Name = "initial", Counter = 0 };
        await repository.CreateAsync(row);
        var first = (await repository.GetByIdAsync(row.Id))!;
        var stale = (await repository.GetByIdAsync(row.Id))!;

        first.Name = "first";
        await repository.UpdateAsync(first);
        Assert.Equal(1, first.Counter);

        stale.Name = "stale";
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => repository.UpdateAsync(stale));
        var stored = (await repository.GetByIdAsync(row.Id))!;
        Assert.Equal(("first", 1), (stored.Name, stored.Counter));
    }

    [Fact]
    public async Task UpdateAsync_ShouldIncrementACounterStoredAsNull()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = RepositoryOver(source);
        var row = new CountedWidget { Id = Guid.NewGuid(), Name = "initial", Counter = null };
        await repository.CreateAsync(row);
        var first = (await repository.GetByIdAsync(row.Id))!;
        var stale = (await repository.GetByIdAsync(row.Id))!;
        Assert.Null(first.Counter);

        first.Name = "first";
        var updated = await repository.UpdateAsync(first);

        Assert.True(updated.IsSuccess);
        Assert.Equal(1, first.Counter);
        var stored = (await repository.GetByIdAsync(row.Id))!;
        Assert.Equal(("first", 1), (stored.Name, stored.Counter));

        stale.Name = "stale";
        await Assert.ThrowsAsync<ConcurrencyConflictException>(() => repository.UpdateAsync(stale));
        Assert.Equal("first", (await repository.GetByIdAsync(row.Id))!.Name);
    }

    [Fact]
    public async Task DeleteAsync_ShouldRemoveARowWhoseCounterIsNull()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = RepositoryOver(source);
        var row = new CountedWidget { Id = Guid.NewGuid(), Name = "initial", Counter = null };
        await repository.CreateAsync(row);
        var read = (await repository.GetByIdAsync(row.Id))!;
        Assert.Null(read.Counter);

        var deleted = await repository.DeleteAsync(read);

        Assert.True(deleted.IsSuccess);
        Assert.Null(await repository.GetByIdAsync(row.Id));
    }

    private static DapperRepository<CountedWidget, Guid> RepositoryOver(NpgsqlDataSource source) => new(
        new DataSourceConnectionFactory(source), TestValidators.Accepting<CountedWidget>(), new SqlNamingOptions(), specs: Specs);
}
