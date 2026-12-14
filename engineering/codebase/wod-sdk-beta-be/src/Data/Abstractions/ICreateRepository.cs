using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Creates validated rows individually or in a batch.</summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
public interface ICreateRepository<TEntity>
    where TEntity : class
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
}
