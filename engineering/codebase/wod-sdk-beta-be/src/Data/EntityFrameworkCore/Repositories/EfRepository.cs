using System.Collections;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Data.Extensions;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Foundation.Validation;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Repositories;

/// <summary>Accesses entities through EF Core with eager, validated writes and filtered reads.</summary>
/// <remarks>
/// The constructor takes the base <see cref="DbContext"/> so the type stays arity-2 and registers as an open generic; in multi-context apps, subclass per context (or register the target context as <see cref="DbContext"/>) — see <c>AddEfRepositories</c>.
/// Each create and update runs the entity's <see cref="IValidator{T}"/> first and returns its failure without writing.
/// </remarks>
/// <typeparam name="TEntity">The entity type.</typeparam>
/// <typeparam name="TId">The primary-key type.</typeparam>
public class EfRepository<TEntity, TId> : IRepository<TEntity, TId>
    where TEntity : class, IEntityWithId<TId>
    where TId : notnull, IEquatable<TId>
{
    /// <summary>The underlying context.</summary>
    protected DbContext Context { get; }

    /// <summary>The entity set for <typeparamref name="TEntity"/>.</summary>
    protected DbSet<TEntity> Set { get; }

    /// <summary>The validator every create and update runs before writing.</summary>
    protected IValidator<TEntity> Validator { get; }

    /// <summary>Initializes the repository over <paramref name="context"/>.</summary>
    /// <param name="context">The underlying context backing all reads and writes.</param>
    /// <param name="validator">The entity's validator, which guards every create and update.</param>
    public EfRepository(DbContext context, IValidator<TEntity> validator)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(validator);
        Context = context;
        Validator = validator;
        Set = context.Set<TEntity>();
    }

    /// <inheritdoc />
    public virtual async Task<TEntity?> GetByIdAsync(TId id, CancellationToken cancellationToken = default)
        => await Set.FirstOrDefaultAsync(e => e.Id.Equals(id), cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public virtual async Task<IReadOnlyList<TEntity>> GetAllAsync(CancellationToken cancellationToken = default)
        => await Set.ToListAsync(cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public virtual Task<bool> ExistsAsync(TId id, CancellationToken cancellationToken = default)
        => Set.AnyAsync(e => e.Id.Equals(id), cancellationToken);

    /// <inheritdoc />
    public virtual Task<int> CountAsync(CancellationToken cancellationToken = default)
        => Set.CountAsync(cancellationToken);

    /// <inheritdoc />
    public virtual async Task<Result<TEntity>> CreateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if ((Validator.Validate(entity) ?? DetachedGraphError(entity)) is { } invalid)
            return Result<TEntity>.Fail(invalid);

        EnsureNoOtherChanges();
        await Set.AddAsync(entity, cancellationToken).ConfigureAwait(false);
        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result<TEntity>.Ok(entity);
    }

    /// <inheritdoc />
    public virtual async Task<Result> CreateRangeAsync(IEnumerable<TEntity> entities, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        var batch = entities as IReadOnlyList<TEntity> ?? [.. entities];
        if (Validator.ValidateEach(batch) is { } invalid)
            return Result.Fail(invalid);

        if (batch.Count == 0)
            return Result.Ok();
        for (var index = 0; index < batch.Count; index++)
        {
            if (DetachedGraphError(batch[index], $"[{index}].") is { } graphError)
                return Result.Fail(graphError);
        }

        EnsureNoOtherChanges();
        await Set.AddRangeAsync(batch, cancellationToken).ConfigureAwait(false);
        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Ok();
    }

    /// <inheritdoc />
    public virtual async Task<Result> UpdateAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var entry = Context.Entry(entity);
        if (entry.State is EntityState.Added or EntityState.Deleted)
            throw new InvalidOperationException("An update requires an existing row without a pending insert or deletion.");
        if (Validator.Validate(entity) is { } invalid)
        {
            if (entry.State is EntityState.Modified or EntityState.Unchanged)
            {
                entry.CurrentValues.SetValues(entry.OriginalValues);
                entry.State = EntityState.Unchanged;
            }

            return Result.Fail(invalid);
        }

        EnsureNoOtherChanges(entity);
        if (entry.State == EntityState.Detached)
        {
            if (DetachedGraphError(entity) is { } graphError)
                return Result.Fail(graphError);

            var tracked = Context.ChangeTracker
                .Entries<TEntity>()
                .FirstOrDefault(candidate =>
                    candidate.State != EntityState.Detached
                    && EqualityComparer<TId>.Default.Equals(candidate.Entity.Id, entity.Id));

            if (tracked is not null)
            {
                throw new InvalidOperationException(
                    $"Cannot update a detached '{typeof(TEntity).Name}' while another instance with key '{entity.Id}' is tracked. "
                    + "Apply accepted changes to the tracked instance.");
            }

            Set.Update(entity);
        }

        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Ok();
    }

    /// <inheritdoc />
    public virtual async Task<Result> DeleteAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (DetachedGraphError(entity) is { } graphError)
            return Result.Fail(graphError);
        EnsureNoOtherChanges(entity);
        Set.Remove(entity);
        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Ok();
    }

    /// <inheritdoc />
    public virtual async Task<Result<bool>> DeleteByIdAsync(TId id, CancellationToken cancellationToken = default)
    {
        var entity = await GetByIdAsync(id, cancellationToken).ConfigureAwait(false);
        if (entity is null)
            return Result<bool>.Ok(false);

        EnsureNoOtherChanges(entity);
        Set.Remove(entity);
        await Context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result<bool>.Ok(true);
    }

    private void EnsureNoOtherChanges(TEntity? target = null)
    {
        foreach (var entry in Context.ChangeTracker.Entries())
        {
            if ((entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                && !ReferenceEquals(entry.Entity, target))
            {
                throw new InvalidOperationException(
                    $"An eager repository write would also save a pending '{entry.Metadata.ClrType.Name}' change. Save it separately.");
            }
        }
    }

    private ValidationError? DetachedGraphError(TEntity entity, string prefix = "")
    {
        var entry = Context.Entry(entity);
        if (entry.State != EntityState.Detached)
            return null;

        foreach (var navigation in entry.Navigations)
        {
            if (navigation.CurrentValue is not { } value
                || (navigation.Metadata.IsCollection && !((IEnumerable)value).Cast<object>().Any()))
                continue;

            return ValidationError.From([new FieldError
            {
                Property = prefix + navigation.Metadata.Name,
                Code = "RepositoryNavigation",
                Message = "Supply foreign keys and write related entities through their own repositories.",
            }]);
        }

        return null;
    }
}
