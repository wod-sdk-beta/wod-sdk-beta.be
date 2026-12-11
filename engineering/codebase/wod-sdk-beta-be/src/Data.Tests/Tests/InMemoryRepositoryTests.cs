using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Tests.Harness;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Testing.Data.Repositories;

namespace WoD.Sdk.Beta.Be.Data.Tests.Tests;

/// <summary>The in-memory repository honours the repository contract by id, with no database, and guards every write with the entity's validator.</summary>
public sealed class InMemoryRepositoryTests
{
    [Fact]
    public async Task Crud_ShouldMatchRowsById()
    {
        IRepository<Note, int> repository = new InMemoryRepository<Note, int>(AcceptingValidator);
        (await repository.CreateAsync(new Note(1, "first"))).IsSuccess.Should().BeTrue();
        (await repository.CreateRangeAsync([new Note(2, "second"), new Note(3, "third")])).IsSuccess.Should().BeTrue();

        (await repository.UpdateAsync(new Note(2, "edited"))).IsSuccess.Should().BeTrue();
        (await repository.DeleteAsync(new Note(3, "a different instance"))).IsSuccess.Should().BeTrue();

        (await repository.GetByIdAsync(2))!.Text.Should().Be("edited");
        (await repository.ExistsAsync(3)).Should().BeFalse();
        (await repository.CountAsync()).Should().Be(2);
        (await repository.GetAllAsync()).Select(note => note.Id).Should().Equal(1, 2);
    }

    [Fact]
    public async Task DeleteByIdAsyncShouldReturnWhetherARowWasRemoved()
    {
        var repository = new InMemoryRepository<Note, int>(AcceptingValidator);
        await repository.CreateAsync(new Note(1, "first"));

        (await repository.DeleteByIdAsync(1)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeTrue();
        (await repository.DeleteByIdAsync(1)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeFalse();
    }

    [Fact]
    public async Task DeletesShouldRunNoValidator()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);
        repository.Rows.Add(new Note(1, " "));
        repository.Rows.Add(new Note(2, " "));

        (await repository.DeleteAsync(new Note(1, " "))).IsSuccess.Should().BeTrue();
        (await repository.DeleteByIdAsync(2)).Should().BeOfType<Result<bool>.Success>().Which.Value.Should().BeTrue();

        repository.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsync_ShouldIgnoreAnUnstoredRow()
    {
        var repository = new InMemoryRepository<Note, int>(AcceptingValidator);

        (await repository.UpdateAsync(new Note(9, "ghost"))).IsSuccess.Should().BeTrue();

        repository.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateAsyncShouldReturnTheStoredEntityWhenValid()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);
        var note = new Note(1, "first");

        var result = await repository.CreateAsync(note);

        result.Should().BeOfType<Result<Note>.Success>().Which.Value.Should().BeSameAs(note);
        repository.Rows.Should().ContainSingle().Which.Should().BeSameAs(note);
    }

    [Fact]
    public async Task CreateAsyncShouldReturnTheValidationErrorAndStoreNothingWhenInvalid()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);

        var result = await repository.CreateAsync(new Note(1, " "));

        var error = result.Should().BeOfType<Result<Note>.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be(nameof(Note.Text));
        repository.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task UpdateAsyncShouldReturnTheValidationErrorAndKeepTheStoredRowWhenInvalid()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);
        await repository.CreateAsync(new Note(1, "first"));

        var result = await repository.UpdateAsync(new Note(1, " "));

        var error = result.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Should().ContainSingle().Which.Property.Should().Be(nameof(Note.Text));
        repository.Rows.Should().ContainSingle().Which.Text.Should().Be("first");
    }

    [Fact]
    public async Task CreateRangeAsyncShouldStoreEveryEntityWhenAllAreValid()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);

        var result = await repository.CreateRangeAsync([new Note(1, "first"), new Note(2, "second")]);

        result.IsSuccess.Should().BeTrue();
        repository.Rows.Select(note => note.Id).Should().Equal(1, 2);
    }

    [Fact]
    public async Task CreateRangeAsyncShouldStoreNoneAndReportTheIndexedPathWhenOneIsInvalid()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);

        var result = await repository.CreateRangeAsync([new Note(1, "first"), new Note(2, " "), new Note(3, "third"), new Note(4, "")]);

        var error = result.Should().BeOfType<Result.Failure>().Which.Error.Should().BeOfType<ValidationError>().Subject;
        error.Failures.Select(failure => failure.Property).Should().Equal("[1].Text", "[3].Text");
        error.Failures.Should().OnlyContain(failure => failure.Code == TestValidators.RuleCode);
        repository.Rows.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateRangeAsyncShouldNotEnumerateALazyBatchTwice()
    {
        var repository = new InMemoryRepository<Note, int>(RejectingBlankText);
        var enumerations = 0;

        IEnumerable<Note> Batch()
        {
            enumerations++;
            yield return new Note(1, "first");
            yield return new Note(2, "second");
        }

        (await repository.CreateRangeAsync(Batch())).IsSuccess.Should().BeTrue();

        enumerations.Should().Be(1);
        repository.Rows.Should().HaveCount(2);
    }

    private static IValidator<Note> AcceptingValidator => TestValidators.Accepting<Note>();

    private static IValidator<Note> RejectingBlankText =>
        TestValidators.Rejecting<Note>(note => string.IsNullOrWhiteSpace(note.Text), nameof(Note.Text));

    private sealed record Note(int Id, string Text) : IEntityWithId<int>;
}
