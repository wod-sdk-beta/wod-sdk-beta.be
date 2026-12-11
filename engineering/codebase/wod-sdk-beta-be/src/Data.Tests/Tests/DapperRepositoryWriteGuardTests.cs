using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Dapper.Repositories;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Every Dapper repository write starts with the entity's validator: a failure returns the <see cref="ValidationError"/> and writes nothing.</summary>
[Collection(DataTestCollection.Name)]
public sealed class DapperRepositoryWriteGuardTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task CreateAsyncShouldStoreAndReturnTheEntityWhenValid()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);
        var widget = NewWidget("valid");

        var result = await repository.CreateAsync(widget);

        result.Should().BeOfType<Result<Widget>.Success>().Which.Value.Should().BeSameAs(widget);
        (await StoredNamesAsync()).Should().Equal("valid");
    }

    [Fact]
    public async Task CreateAsyncShouldReturnTheValidationErrorAndWriteNothingWhenInvalid()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);

        var result = await repository.CreateAsync(NewWidget(""));

        var error = result.Should().BeOfType<Result<Widget>.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be(nameof(Widget.Name));
        (await repository.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task UpdateAsyncShouldPersistTheChangeWhenValid()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);
        var widget = await SeedAsync("before");
        widget.Name = "after";

        var result = await repository.UpdateAsync(widget);

        result.IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().Equal("after");
    }

    [Fact]
    public async Task UpdateAsyncShouldReturnTheValidationErrorAndKeepTheStoredRowWhenInvalid()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);
        var widget = await SeedAsync("before");
        widget.Name = "";

        var result = await repository.UpdateAsync(widget);

        var error = result.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be(nameof(Widget.Name));
        (await StoredNamesAsync()).Should().Equal("before");
    }

    [Fact]
    public async Task CreateRangeAsyncShouldStoreEveryEntityWhenAllAreValid()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);

        var result = await repository.CreateRangeAsync([NewWidget("one"), NewWidget("two")]);

        result.IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().BeEquivalentTo("one", "two");
    }

    [Fact]
    public async Task CreateRangeAsyncShouldStoreNoneAndReportTheIndexedPathWhenOneIsInvalid()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);

        var result = await repository.CreateRangeAsync([NewWidget("one"), NewWidget(""), NewWidget("three")]);

        var error = result.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be("[1].Name");
        (await repository.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task CreateRangeAsyncShouldSucceedWithoutWritingWhenTheBatchIsEmpty()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);

        (await repository.CreateRangeAsync([])).IsSuccess.Should().BeTrue();
        (await repository.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task DeleteByIdAsyncShouldReturnWhetherARowWasRemovedAndRunNoValidator()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);
        var widget = await SeedAsync("");

        (await repository.DeleteByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeTrue();
        (await repository.DeleteByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeFalse();
        (await StoredNamesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsyncShouldRemoveTheRowAndRunNoValidator()
    {
        await using var source = NpgsqlDataSource.Create(TestDb.ConnectionString);
        var repository = NewRepository(source);
        var widget = await SeedAsync("");

        var result = await repository.DeleteAsync(widget);

        result.IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().BeEmpty();
    }

    private static DapperRepository<Widget, Guid> NewRepository(NpgsqlDataSource source) =>
        new(
            new DataSourceConnectionFactory(source),
            TestValidators.Rejecting<Widget>(widget => string.IsNullOrEmpty(widget.Name), nameof(Widget.Name)));

    private static Widget NewWidget(string name) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        CreatedAt = DateTimeOffset.UnixEpoch,
        UpdatedAt = DateTimeOffset.UnixEpoch,
    };

    /// <summary>Stores a row behind the guard's back, so an update or delete has something to act on.</summary>
    private async Task<Widget> SeedAsync(string name)
    {
        await using var context = TestDb.NewContext();
        var widget = NewWidget(name);
        context.Widgets.Add(widget);
        await context.SaveChangesAsync();
        return widget;
    }

    private async Task<List<string>> StoredNamesAsync()
    {
        await using var context = TestDb.NewContext();
        return await context.Widgets.AsNoTracking().Select(widget => widget.Name).ToListAsync();
    }
}
