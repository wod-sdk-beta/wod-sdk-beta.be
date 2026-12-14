using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Testing.Data.EntityFrameworkCore;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>Every EF repository write starts with the entity's validator: a failure returns the <see cref="ValidationError"/> and writes nothing.</summary>
[Collection(DataTestCollection.Name)]
public sealed class EfRepositoryWriteGuardTests(DataTestDb testDb)
    : RelationalTestBase<DataTestDb, DataTestDbContext>(testDb)
{
    [Fact]
    public async Task CreateAsyncShouldStoreAndReturnTheEntityWhenValid()
    {
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);
        var widget = NewWidget("valid");

        var result = await repository.CreateAsync(widget);

        result.Should().BeOfType<Result<Widget>.Success>().Which.Value.Should().BeSameAs(widget);
        (await StoredNamesAsync()).Should().Equal("valid");
    }

    [Fact]
    public async Task CreateAsyncShouldReturnTheValidationErrorAndWriteNothingWhenInvalid()
    {
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);

        var result = await repository.CreateAsync(NewWidget(""));

        var error = result.Should().BeOfType<Result<Widget>.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be(nameof(Widget.Name));
        context.ChangeTracker.Entries().Should().BeEmpty("a rejected entity is never added to the context");
        (await StoredNamesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsyncShouldPersistTheChangeWhenValid()
    {
        var widget = await SeedAsync("before");
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);
        var tracked = await context.Widgets.SingleAsync(row => row.Id == widget.Id);
        tracked.Name = "after";

        var result = await repository.UpdateAsync(tracked);

        result.IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().Equal("after");
    }

    [Fact]
    public async Task UpdateAsyncShouldReturnTheValidationErrorAndKeepTheStoredRowWhenInvalid()
    {
        var widget = await SeedAsync("before");
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);
        var tracked = await context.Widgets.SingleAsync(row => row.Id == widget.Id);
        tracked.Name = "";

        var result = await repository.UpdateAsync(tracked);

        var error = result.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be(nameof(Widget.Name));
        (await StoredNamesAsync()).Should().Equal("before");
    }

    [Fact]
    public async Task RejectedUpdateShouldNotLeakIntoTheNextWriteInTheSameScope()
    {
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);
        var first = NewWidget("before");
        (await repository.CreateAsync(first)).IsSuccess.Should().BeTrue();

        first.Name = "";
        (await repository.UpdateAsync(first)).IsSuccess.Should().BeFalse();
        (await repository.CreateAsync(NewWidget("second"))).IsSuccess.Should().BeTrue();

        first.Name.Should().Be("before");
        (await StoredNamesAsync()).Should().BeEquivalentTo("before", "second");
        first.Name = "corrected";
        (await repository.UpdateAsync(first)).IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().BeEquivalentTo("corrected", "second");
    }

    [Fact]
    public async Task EagerWriteShouldLeaveUnrelatedChangesForTheirOwner()
    {
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);
        var first = NewWidget("before");
        (await repository.CreateAsync(first)).IsSuccess.Should().BeTrue();
        first.Name = "pending";
        var second = NewWidget("second");

        var write = () => repository.CreateAsync(second);
        await write.Should().ThrowAsync<InvalidOperationException>().WithMessage("*pending*");
        context.Entry(second).State.Should().Be(EntityState.Detached);
        context.Entry(first).State.Should().Be(EntityState.Modified);
        (await repository.CreateRangeAsync([])).IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().Equal("before");

        (await repository.UpdateAsync(first)).IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().Equal("pending");
    }

    [Fact]
    public async Task CreateRangeAsyncShouldStoreEveryEntityWhenAllAreValid()
    {
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);

        var result = await repository.CreateRangeAsync([NewWidget("one"), NewWidget("two")]);

        result.IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().BeEquivalentTo("one", "two");
    }

    [Fact]
    public async Task CreateRangeAsyncShouldStoreNoneAndReportTheIndexedPathWhenOneIsInvalid()
    {
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);

        var result = await repository.CreateRangeAsync([NewWidget("one"), NewWidget(""), NewWidget("three")]);

        var error = result.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be("[1].Name");
        context.ChangeTracker.Entries().Should().BeEmpty("a rejected batch is never added to the context");
        (await StoredNamesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteByIdAsyncShouldReturnWhetherARowWasRemovedAndRunNoValidator()
    {
        var widget = await SeedAsync("");
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);

        (await repository.DeleteByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeTrue();
        (await repository.DeleteByIdAsync(widget.Id)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeFalse();
        (await StoredNamesAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task DeleteAsyncShouldRemoveTheRowAndRunNoValidator()
    {
        var widget = await SeedAsync("");
        await using var context = TestDb.NewContext();
        var repository = NewRepository(context);
        var tracked = await context.Widgets.SingleAsync(row => row.Id == widget.Id);

        var result = await repository.DeleteAsync(tracked);

        result.IsSuccess.Should().BeTrue();
        (await StoredNamesAsync()).Should().BeEmpty();
    }

    private static EfRepository<Widget, Guid> NewRepository(DbContext context) =>
        new(context, TestValidators.Rejecting<Widget>(widget => string.IsNullOrEmpty(widget.Name), nameof(Widget.Name)));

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
