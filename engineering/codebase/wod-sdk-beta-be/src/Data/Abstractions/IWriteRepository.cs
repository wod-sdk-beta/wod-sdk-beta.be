using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Defines write-only data access for an aggregate, keyed by <typeparamref name="TId"/> (<c>Create</c>/<c>Update</c>/<c>Delete</c>). The read half is <see cref="IReadRepository{TEntity, TId}"/>; in a CQRS split writes bind to EF Core and reads to Dapper.</summary>
/// <remarks>
/// Implementations persist immediately (call SaveChanges). Every write returns a result: <c>CreateAsync</c>, <c>CreateRangeAsync</c> and <c>UpdateAsync</c> start by running the
/// entity's validator and, when it reports a failure, return that <c>ValidationError</c> and write nothing; the deletes run no validator.
/// </remarks>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
public interface IWriteRepository<TEntity, in TId> : ICreateRepository<TEntity>, IUpdateRepository<TEntity>
    where TEntity : class, IEntityWithId<TId>
    where TId : notnull, IEquatable<TId>
{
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
