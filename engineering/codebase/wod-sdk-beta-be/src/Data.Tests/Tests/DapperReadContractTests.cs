using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

[Collection(DataTestCollection.Name)]
public sealed class DapperReadContractTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task AllGeneratedReadsExcludeSoftDeletedRows()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var factory = new DataSourceConnectionFactory(source);
        var repository = new DapperRepository<SoftWidget, Guid>(factory, TestValidators.Accepting<SoftWidget>());
        var alive = new SoftWidget { Id = Guid.NewGuid(), Name = "alive" };
        var deleted = new SoftWidget { Id = Guid.NewGuid(), Name = "deleted", DeletedAt = DateTimeOffset.UtcNow };
        await repository.CreateRangeAsync([alive, deleted]);
        Assert.Single(await repository.GetAllAsync());
        Assert.Equal(1, await repository.CountAsync());
        Assert.Null(await repository.GetByIdAsync(deleted.Id));
        Assert.False(await repository.ExistsAsync(deleted.Id));
        Assert.NotNull(await repository.GetByIdAsync(alive.Id));
        Assert.True(await repository.ExistsAsync(alive.Id));
        var administrative = new IncludingDeletedRepository(factory, TestValidators.Accepting<SoftWidget>());
        Assert.Equal(2, await administrative.CountAsync());
        Assert.NotNull(await administrative.GetByIdAsync(deleted.Id));
    }

    [Fact]
    public async Task ReadOnlyRegistrationReadsRowsAndExcludesSoftDeletedWithoutAValidator()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var factory = new DataSourceConnectionFactory(source);
        var alive = new SoftWidget { Id = Guid.NewGuid(), Name = "alive" };
        var deleted = new SoftWidget { Id = Guid.NewGuid(), Name = "deleted", DeletedAt = DateTimeOffset.UtcNow };
        await new DapperRepository<SoftWidget, Guid>(factory, TestValidators.Accepting<SoftWidget>()).CreateRangeAsync([alive, deleted]);
        var services = new ServiceCollection();
        services.AddSingleton<IDbConnectionFactory>(factory);
        services.AddDapperReadRepository<SoftWidget, Guid>();
        await using var provider = services.BuildServiceProvider();
        var reads = provider.GetRequiredService<IReadRepository<SoftWidget, Guid>>();

        Assert.Single(await reads.GetAllAsync());
        Assert.Equal(1, await reads.CountAsync());
        Assert.Null(await reads.GetByIdAsync(deleted.Id));
        Assert.False(await reads.ExistsAsync(deleted.Id));
        Assert.Equal("alive", (await reads.GetByIdAsync(alive.Id))!.Name);
        Assert.True(await reads.ExistsAsync(alive.Id));
    }

    [Fact]
    public async Task DapperReadCarriesXminIntoEfConcurrencyChecks()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = new DapperRepository<XminWidget, Guid>(new DataSourceConnectionFactory(source), TestValidators.Accepting<XminWidget>());
        var row = new XminWidget { Id = Guid.NewGuid(), Name = "initial" };
        await repository.CreateAsync(row);
        XminWidget read = (await repository.GetByIdAsync(row.Id))!;
        Assert.NotEqual(0u, read.Xmin);
        Assert.Equal(read.Xmin, (await repository.GetAllAsync()).Single().Xmin);

        await using var context = TestDb.NewContext();
        context.Attach(read);
        read.Name = "ef-write";
        await context.SaveChangesAsync();
        Assert.Equal("ef-write", (await repository.GetByIdAsync(row.Id))!.Name);

        XminWidget stale = (await repository.GetByIdAsync(row.Id))!;
        read.Name = "concurrent";
        await context.SaveChangesAsync();
        await using var other = TestDb.NewContext();
        other.Attach(stale);
        stale.Name = "stale";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => other.SaveChangesAsync());
    }

    private sealed class IncludingDeletedRepository(IDbConnectionFactory factory, IValidator<SoftWidget> validator)
        : DapperRepository<SoftWidget, Guid>(factory, validator)
    {
        protected override bool IncludeSoftDeleted => true;
    }
}
