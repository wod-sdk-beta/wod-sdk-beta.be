using WoD.Sdk.Beta.Be.Foundation.Validation;

namespace WoD.Sdk.Beta.Be.Data.Extensions;

/// <summary>Extends entity validators with the guard that starts a repository write.</summary>
/// <remarks>
/// A repository write validates first and returns the failure before it touches the store. A single write calls
/// <see cref="IValidator{T}.Validate"/> itself; a batch write goes through <see cref="ValidateEach{TEntity}"/> so one invalid entity
/// rejects the whole batch with an error that says which entity failed.
/// </remarks>
public static class ValidatorWriteGuardExtensions
{
    /// <summary>Validates every entity of a batch and returns one error for the whole batch, or <see langword="null"/> when all are valid.</summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="validator">The entity's validator.</param>
    /// <param name="entities">The batch, in write order.</param>
    /// <returns>The batch's <see cref="ValidationError"/>, whose field errors carry the entity's index in their path as <c>[{index}].{Property}</c> (just <c>[{index}]</c> for an entity-level failure); <see langword="null"/> when nothing failed.</returns>
    /// <exception cref="ArgumentException"><paramref name="entities"/> contains a <see langword="null"/> element.</exception>
    public static ValidationError? ValidateEach<TEntity>(this IValidator<TEntity> validator, IReadOnlyList<TEntity> entities)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(entities);

        List<FieldError>? failures = null;
        for (var index = 0; index < entities.Count; index++)
        {
            if (entities[index] is not { } entity)
                throw new ArgumentException($"The batch holds a null {typeof(TEntity).Name} at index {index}.", nameof(entities));

            if (validator.Validate(entity) is not { } error)
                continue;

            failures ??= [];
            foreach (var failure in error.Failures)
                failures.Add(failure with { Property = IndexedPath(index, failure.Property) });
        }

        return failures is null ? null : ValidationError.From(failures);
    }

    /// <summary>Resolves the entity's validator from the container, failing with a message that names the entity when none is registered.</summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="services">The container the repository is resolved from.</param>
    /// <exception cref="InvalidOperationException">No <see cref="IValidator{T}"/> is registered for <typeparamref name="TEntity"/>.</exception>
    internal static IValidator<TEntity> GetRequiredEntityValidator<TEntity>(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var entity = typeof(TEntity).Name;
        return services.GetService(typeof(IValidator<TEntity>)) as IValidator<TEntity>
            ?? throw new InvalidOperationException(
                $"No validator is registered for entity '{entity}'. A repository write validates the entity first, so register IValidator<{entity}> "
                + $"(for example AddFluentValidatorsFromAssemblies, or AddSingleton<IValidator<{entity}>, ...>) before resolving its repository.");
    }

    private static string IndexedPath(int index, string property) =>
        string.IsNullOrEmpty(property) ? $"[{index}]" : $"[{index}].{property}";
}
