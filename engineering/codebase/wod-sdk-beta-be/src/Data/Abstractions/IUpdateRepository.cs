using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Data.Abstractions;

/// <summary>Updates one validated row.</summary>
/// <typeparam name="TEntity">The entity type.</typeparam>
public interface IUpdateRepository<in TEntity>
    where TEntity : class
{
    /// <summary>Persists changes to an existing <paramref name="entity"/>, or returns a failed result carrying the validator's <c>ValidationError</c> when the entity is invalid.</summary>
    /// <param name="entity">The candidate carrying the changes the repository allows.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <remarks>An invalid entity writes nothing. The repository defines which properties it accepts.</remarks>
    Task<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default);
}
