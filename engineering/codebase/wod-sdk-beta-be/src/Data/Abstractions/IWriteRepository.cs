using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines write-only data access for an aggregate, keyed by <typeparamref name="TId"/> (<c>Create</c>/<c>Update</c>/<c>Delete</c>). The read half is <see cref="IReadRepository{TEntity, TId}"/>; in a CQRS split writes bind to EF Core and reads to Dapper.</summary>
/// <remarks>
/// Implementations persist immediately (call SaveChanges). Every write returns a result: <c>CreateAsync</c>, <c>CreateRangeAsync</c> and <c>UpdateAsync</c> start by running the
/// entity's validator and, when it reports a failure, return that <c>ValidationError</c> and write nothing; the deletes run no validator.
/// </remarks>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
public interface IWriteRepository<TEntity, in TId>
    where TEntity : class, IEntityWithId<TId>
    where TId : notnull, IEquatable<TId>
{
    /// <summary>Persists a new <paramref name="entity"/> and returns it (with any store-generated values populated), or a failed result carrying the validator's <c>ValidationError</c> when the entity is invalid.</summary>
    /// <param name="entity">The entity to insert.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <remarks>An invalid entity writes nothing.</remarks>
    Task<Result<TEntity>> CreateAsync(TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>Persists a batch of new entities, or returns a failed result carrying one <c>ValidationError</c> when any entity is invalid.</summary>
    /// <param name="entities">The entities to insert.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <remarks>Every entity is validated before any is written, so one invalid entity writes none. The error's field errors carry the entity's index in their path as <c>[{index}].{Property}</c>.</remarks>
    Task<Result> CreateRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default);

    /// <summary>Persists changes to an existing <paramref name="entity"/>, or returns a failed result carrying the validator's <c>ValidationError</c> when the entity is invalid.</summary>
    /// <param name="entity">The tracked entity whose accepted properties changed, or a detached entity when no instance with the same key is tracked.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <remarks>An invalid entity writes nothing. A replacement copy is rejected while the original instance is tracked. A detached update marks its complete mapped state as modified.</remarks>
    Task<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>Removes an existing <paramref name="entity"/>.</summary>
    /// <param name="entity">The entity to remove.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <remarks>Runs no validator.</remarks>
    Task<Result> DeleteAsync(TEntity entity, CancellationToken cancellationToken = default);

    /// <summary>Removes the entity with the given <paramref name="id"/> if it exists; the result carries whether a row was removed.</summary>
    /// <param name="id">The primary key of the entity to remove.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <remarks>Runs no validator. The result value is <see langword="true"/> when a row was removed and <see langword="false"/> when none matched.</remarks>
    Task<Result<bool>> DeleteByIdAsync(TId id, CancellationToken cancellationToken = default);
}
