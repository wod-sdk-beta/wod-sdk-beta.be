using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>The generated Dapper writes answer a missing row, a soft-deleted row and a purge as the EF repository does.</summary>
[Collection(DataTestCollection.Name)]
public sealed class DapperDeleteSemanticsTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task UpdateAndDeleteOfAMissingRow_ShouldReturnNotFound()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = new DapperRepository<Widget, Guid>(new DataSourceConnectionFactory(source), TestValidators.Rejecting<Widget>(_ => false, nameof(Widget.Name)));
        var missing = new Widget { Id = Guid.NewGuid(), Name = "ghost", CreatedAt = DateTimeOffset.UnixEpoch, UpdatedAt = DateTimeOffset.UnixEpoch };

        AssertNotFound(await repository.UpdateAsync(missing));
        AssertNotFound(await repository.DeleteAsync(missing));
        (await repository.DeleteByIdAsync(missing.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeFalse();
    }

    [Fact]
    public async Task DeleteOfASoftDeleteEntity_ShouldStampItAndKeepTheRow()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewSoftRepository(source);
        var widget = await SeedAsync("kept");

        (await repository.DeleteByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeTrue();

        (await StoredAsync(widget.Id)).Should().NotBeNull().And.Match<SoftWidget>(row => row.DeletedAt != null);
        (await repository.GetByIdAsync(widget.Id)).Should().BeNull("a soft-deleted row is hidden from reads");
        (await repository.DeleteByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeFalse("it is already deleted");
    }

    [Fact]
    public async Task UpdateAndDeleteOfASoftDeletedRow_ShouldReturnNotFoundAndChangeNothing()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewSoftRepository(source);
        var widget = await SeedAsync("before");
        await repository.DeleteByIdAsync(widget.Id);
        widget.Name = "after";

        AssertNotFound(await repository.UpdateAsync(widget));
        AssertNotFound(await repository.DeleteAsync(widget));

        (await StoredAsync(widget.Id))!.Name.Should().Be("before");
    }

    [Fact]
    public async Task Purge_ShouldRemoveTheRowPhysically()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewSoftRepository(source);
        var widget = await SeedAsync("gone");
        await repository.DeleteByIdAsync(widget.Id);

        (await repository.PurgeByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeTrue();

        (await StoredAsync(widget.Id)).Should().BeNull();
    }

    private static void AssertNotFound(Result result) =>
        result.Should().BeOfType<Result.Failure>().Which.Error.Type.Should().Be(AppErrorType.NotFound);

    private static DapperRepository<SoftWidget, Guid> NewSoftRepository(NpgsqlDataSource source) =>
        new(new DataSourceConnectionFactory(source), TestValidators.Rejecting<SoftWidget>(_ => false, nameof(SoftWidget.Name)));

    private async Task<SoftWidget> SeedAsync(string name)
    {
        await using var context = TestDb.NewContext();
        var widget = new SoftWidget { Id = Guid.NewGuid(), Name = name };
        context.SoftWidgets.Add(widget);
        await context.SaveChangesAsync();
        return widget;
    }

    private async Task<SoftWidget?> StoredAsync(Guid id)
    {
        await using var context = TestDb.NewContext();
        return await context.SoftWidgets.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(widget => widget.Id == id);
    }
}
