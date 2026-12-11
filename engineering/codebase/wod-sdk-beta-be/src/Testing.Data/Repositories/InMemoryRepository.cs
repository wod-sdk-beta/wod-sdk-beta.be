using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Identifiers;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;

namespace WoD.Sdk.Beta.Be.Testing.Data.Repositories;

/// <summary>Keeps entities in a list behind the SDK repository contract, for tests that need no database.</summary>
/// <remarks>
///   - entities are matched by <see cref="IHasId{TId}.Id"/>, never by reference
///   - <see cref="CreateAsync"/>, <see cref="CreateRangeAsync"/> and <see cref="UpdateAsync"/> run the entity's validator first and store nothing when it fails, as the real repositories do
///   - <see cref="UpdateAsync"/> replaces the stored row with the same id and is a no-op when none is stored
///   - not thread-safe; seed and read <see cref="Rows"/> directly to arrange and assert
/// </remarks>
/// <typeparam name="TEntity">The stored entity.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
public class InMemoryRepository<TEntity, TId> : IRepository<TEntity, TId>
    where TEntity : class, IEntityWithId<TId>
    where TId : notnull, IEquatable<TId>
{
    private readonly IValidator<TEntity> _validator;

    /// <summary>Initializes the repository with the validator that guards its writes.</summary>
    /// <param name="validator">The entity's validator, which guards every create and update.</param>
    public InMemoryRepository(IValidator<TEntity> validator)
    {
        ArgumentNullException.ThrowIfNull(validator);
        _validator = validator;
    }

    /// <summary>Gets the stored entities, in insertion order.</summary>
    public List<TEntity> Rows { get; } = [];

    /// <inheritdoc />
    public Task<TEntity?> GetByIdAsync(TId id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Rows.FirstOrDefault(row => row.Id.Equals(id)));

    /// <inheritdoc />
    public Task<IReadOnlyList<TEntity>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TEntity>>([.. Rows]);

    /// <inheritdoc />
    public Task<bool> ExistsAsync(TId id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Rows.Exists(row => row.Id.Equals(id)));

    /// <inheritdoc />
    public Task<int> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult(Rows.Count);

    /// <inheritdoc />
    public Task<Result<TEntity>> CreateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_validator.Validate(entity) is { } invalid)
            return Task.FromResult(Result<TEntity>.Fail(invalid));

        Rows.Add(entity);
        return Task.FromResult(Result<TEntity>.Ok(entity));
    }

    /// <inheritdoc />
    public Task<Result> CreateRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entities);

        var batch = entities as IReadOnlyList<TEntity> ?? [.. entities];
        if (_validator.ValidateEach(batch) is { } invalid)
            return Task.FromResult(Result.Fail(invalid));

        Rows.AddRange(batch);
        return Task.FromResult(Result.Ok());
    }

    /// <inheritdoc />
    public Task<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (_validator.Validate(entity) is { } invalid)
            return Task.FromResult(Result.Fail(invalid));

        var index = Rows.FindIndex(row => row.Id.Equals(entity.Id));
        if (index >= 0)
            Rows[index] = entity;
        return Task.FromResult(Result.Ok());
    }

    /// <inheritdoc />
    public Task<Result> DeleteAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);

        Rows.RemoveAll(row => row.Id.Equals(entity.Id));
        return Task.FromResult(Result.Ok());
    }

    /// <inheritdoc />
    public Task<Result<bool>> DeleteByIdAsync(TId id, CancellationToken cancellationToken = default) =>
        Task.FromResult(Result<bool>.Ok(Rows.RemoveAll(row => row.Id.Equals(id)) > 0));
}
