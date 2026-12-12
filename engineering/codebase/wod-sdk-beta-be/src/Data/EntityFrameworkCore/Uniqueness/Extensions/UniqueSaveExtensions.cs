using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Uniqueness.Extensions;

/// <summary>Extends EF Core saves with unique-constraint conflicts reported as results inside a transaction.</summary>
public static class UniqueSaveExtensions
{
    private const string Savepoint = "sdk_unique_save";
    private const int SqliteConstraint = 19;
    private const int SqliteConstraintUnique = 2067;
    private const int SqliteConstraintPrimaryKey = 1555;

    /// <summary>Saves pending changes under a savepoint, reporting a unique-constraint conflict instead of throwing.</summary>
    /// <param name="context">The context, with an active transaction.</param>
    /// <param name="constraintName">The PostgreSQL constraint that counts as a conflict; <see langword="null"/> accepts any unique one.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns><see langword="true"/> when saved; <see langword="false"/> when the constraint rejected the write.</returns>
    /// <remarks>Detaches the one entity the violation names; two or more rethrow. Pass a candidate when other inserts are pending.</remarks>
    /// <exception cref="InvalidOperationException">No transaction is active.</exception>
    [Obsolete("Pass the entity being inserted: TrySaveChangesUniqueAsync(candidate, constraintName, cancellationToken).")]
    public static Task<bool> TrySaveChangesUniqueAsync(
        this DbContext context,
        string? constraintName = null,
        CancellationToken cancellationToken = default) =>
        TrySaveAsync(context, candidate: null, constraintName, cancellationToken);

    /// <summary>Saves pending changes under a savepoint, reporting a unique conflict on <paramref name="candidate"/> instead of throwing.</summary>
    /// <param name="context">The context, with an active transaction.</param>
    /// <param name="candidate">The tracked entity whose insert may collide.</param>
    /// <param name="constraintName">The PostgreSQL constraint that counts as a conflict; <see langword="null"/> accepts any unique one.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns><see langword="true"/> when saved; <see langword="false"/> when the constraint rejected the candidate.</returns>
    /// <remarks>Only the candidate is detached; a conflict from any other entity throws.</remarks>
    /// <exception cref="InvalidOperationException">No transaction is active.</exception>
    public static Task<bool> TrySaveChangesUniqueAsync(
        this DbContext context,
        object candidate,
        string? constraintName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        return TrySaveAsync(context, candidate, constraintName, cancellationToken);
    }

    internal static async Task<bool> TrySaveAsync(
        DbContext context, object? candidate, string? constraintName, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        IDbContextTransaction transaction = context.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Unique saves require an active database transaction.");

        await transaction.CreateSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.ReleaseSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception.InnerException, constraintName))
        {
            await transaction.RollbackToSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
            await transaction.ReleaseSavepointAsync(Savepoint, cancellationToken).ConfigureAwait(false);
            var added = exception.Entries.Where(entry => entry.State == EntityState.Added
                && (candidate is null || ReferenceEquals(entry.Entity, candidate))).ToList();
            if (candidate is not null ? added.Count == 0 : added.Count > 1)
            {
                throw; // without a candidate, several named inserts cannot say which one collided
            }

            foreach (var entry in added)
            {
                entry.State = EntityState.Detached;
            }

            return false;
        }
    }

    /// <summary>Adds <paramref name="entity"/> with generated keys until one saves or the attempts run out.</summary>
    /// <typeparam name="TEntity">The entity type.</typeparam>
    /// <param name="context">The context, with an active transaction.</param>
    /// <param name="entity">The entity to insert.</param>
    /// <param name="applyKey">Writes a candidate key onto the entity.</param>
    /// <param name="nextKey">Produces the next random candidate key.</param>
    /// <param name="maxAttempts">The most candidates tried; bounded so a saturated key space cannot spin.</param>
    /// <param name="constraintName">The unique constraint on the key; <see langword="null"/> accepts any unique one.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The saved key, or <see langword="null"/> when every attempt collided.</returns>
    public static async Task<string?> SaveWithGeneratedKeyAsync<TEntity>(
        this DbContext context,
        TEntity entity,
        Action<TEntity, string> applyKey,
        Func<string> nextKey,
        int maxAttempts,
        string? constraintName = null,
        CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(applyKey);
        ArgumentNullException.ThrowIfNull(nextKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string key = nextKey();
            applyKey(entity, key);
            context.Add(entity);
            if (await TrySaveAsync(context, entity, constraintName, cancellationToken).ConfigureAwait(false))
            {
                return key;
            }
        }

        return null;
    }

    internal static bool IsUniqueViolation(Exception? cause, string? constraintName) => cause switch
    {
        PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres =>
            constraintName is null || string.Equals(postgres.ConstraintName, constraintName, StringComparison.Ordinal),
        SqliteException { SqliteErrorCode: SqliteConstraint } sqlite =>
            sqlite.SqliteExtendedErrorCode is SqliteConstraintUnique or SqliteConstraintPrimaryKey,
        _ => false,
    };
}
