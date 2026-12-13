using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Tracking;
using WoD.Sdk.Beta.Be.Data.Sessions;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Transactions;

/// <summary>Extends a DbContext with one atomic unit of work that joins the current transaction or begins its own.</summary>
/// <remarks>Described in <c>Data/EntityFrameworkCore/Transactions/transactions.md</c>.</remarks>
public static class DbContextTransactionExtensions
{
    private static int _savepointSequence;

    /// <summary>Runs <paramref name="work"/> atomically: in its own transaction, in a unit of the data session that owns the current one, or in a savepoint of it.</summary>
    /// <param name="context">The context whose transaction the work joins or begins.</param>
    /// <param name="work">The work; repeatable, because a retrying execution strategy reruns an owned unit.</param>
    /// <param name="keep">Decides from the value whether to commit; null commits every value. A false keep rolls back and still returns the value.</param>
    /// <param name="cancellationToken">Cancels the work and its commit.</param>
    /// <exception cref="InvalidOperationException">An ambient TransactionScope is active, the joined transaction has no savepoints, the context has unsaved changes and no transaction to join, or the data session that owns the transaction refuses a unit (a connection lease is open, <see cref="DataSessionOptions.MaxDepth"/> is reached, the session is faulted) or finds a session unit left open inside this one.</exception>
    public static async Task<T> InTransactionAsync<T>(
        this DbContext context,
        Func<CancellationToken, Task<T>> work,
        Func<T, bool>? keep = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(work);
        if (!context.Database.IsRelational())
        {
            return await RunUnprotectedAsync(context, work, keep, cancellationToken).ConfigureAwait(false);
        }
        if (System.Transactions.Transaction.Current is not null)
        {
            throw new InvalidOperationException("InTransactionAsync cannot join an ambient TransactionScope.");
        }
        IDbContextTransaction? current = context.Database.CurrentTransaction;
        if (current is not null)
        {
            return DataSessionOwners.TryGet(context, out IDataSession? session)
                ? await RunInSessionUnitAsync(session, work, keep, cancellationToken).ConfigureAwait(false)
                : await RunInSavepointAsync(context, current, work, keep, cancellationToken).ConfigureAwait(false);
        }
        RefuseUnsavedChanges(context);
        OwnedOutcome<T> outcome = await context.Database.CreateExecutionStrategy()
            .ExecuteAsync(token => RunOwnedAsync(context, work, keep, token), cancellationToken)
            .ConfigureAwait(false);
        await DbContextCommitHookExtensions.RunAsync(context, outcome.Hooks).ConfigureAwait(false); // outside the strategy, so a strategy retry can never rerun an action
        return outcome.Value;
    }

    /// <summary>Runs <paramref name="work"/> atomically; an exception rolls it back.</summary>
    /// <param name="context">The context whose transaction the work joins or begins.</param>
    /// <param name="work">The work; repeatable, because a retrying execution strategy reruns an owned unit.</param>
    /// <param name="cancellationToken">Cancels the work and its commit.</param>
    public static async Task InTransactionAsync(
        this DbContext context,
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        await context.InTransactionAsync<bool>(
            async token =>
            {
                await work(token).ConfigureAwait(false);
                return true;
            },
            null,
            cancellationToken).ConfigureAwait(false);
    }

    private static async Task<OwnedOutcome<T>> RunOwnedAsync<T>(
        DbContext context, Func<CancellationToken, Task<T>> work, Func<T, bool>? keep, CancellationToken cancellationToken)
    {
        var checkpoint = ChangeTrackerCheckpoint.Capture(context);
        LibraryUnitStack stack = LibraryUnitStack.For(context);
        CommitHookFrame frame = stack.PushOwned();
        try
        {
            await using IDbContextTransaction transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            T value;
            try
            {
                value = await work(cancellationToken).ConfigureAwait(false);
                if (keep is null || keep(value))
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                    await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                    return new OwnedOutcome<T>(value, frame.Take());
                }
            }
            catch
            {
                await TryAsync(() => transaction.RollbackAsync(CancellationToken.None)).ConfigureAwait(false);
                RestoreOrClear(context, checkpoint);
                throw;
            }
            try
            {
                await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                RestoreOrClear(context, checkpoint);
            }
            return new OwnedOutcome<T>(value, []);
        }
        finally
        {
            stack.Pop(frame); // a rollback, a failure or an uncertain commit drops the actions with the frame
        }
    }

    /// <summary>Runs the work as a unit of the data session that owns the transaction, so hooks, savepoints and dedup form one tree with the session's own units.</summary>
    /// <remarks>
    ///   The session saves, names the savepoint, captures the tracker, and refuses past <see cref="DataSessionOptions.MaxDepth"/> or with a connection lease open.
    ///   A kept unit completes and moves its actions to the parent unit; a discarded or failed unit abandons, which drops its commit actions and runs its rollback actions.
    ///   A failing savepoint rollback faults the session, and the unit's disposal then rolls the whole transaction back, so the unit always leaves the session's stack and the root settles;
    ///   a failure while cleaning up after the work's own failure never replaces that failure.
    /// </remarks>
    private static async Task<T> RunInSessionUnitAsync<T>(
        IDataSession session,
        Func<CancellationToken, Task<T>> work,
        Func<T, bool>? keep,
        CancellationToken cancellationToken)
    {
        IDataUnit unit = await session.BeginAsync(cancellationToken).ConfigureAwait(false);
        T value;
        try
        {
            value = await work(cancellationToken).ConfigureAwait(false);
            if (keep is null || keep(value))
            {
                await unit.CompleteAsync(cancellationToken).ConfigureAwait(false);
                return value;
            }
        }
        catch
        {
            await TryAsync(() => SettleFailedAsync(unit)).ConfigureAwait(false); // a failed completion lands here too: the unit is never left unsettled
            throw;
        }
        try
        {
            await unit.AbandonAsync().ConfigureAwait(false);
        }
        catch
        {
            await TryAsync(() => unit.DisposeAsync().AsTask()).ConfigureAwait(false); // a discard whose rollback fails: the error propagates, the session is faulted and the unit's disposal ends the transaction
            throw;
        }
        return value;
    }

    /// <summary>Abandons the unit; when that fails it disposes the unit, which a faulted session answers with a rollback of the whole transaction, so the unit leaves the stack.</summary>
    private static async Task SettleFailedAsync(IDataUnit unit)
    {
        try
        {
            await unit.AbandonAsync().ConfigureAwait(false);
        }
        catch
        {
            await unit.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static async Task<T> RunInSavepointAsync<T>(
        DbContext context,
        IDbContextTransaction transaction,
        Func<CancellationToken, Task<T>> work,
        Func<T, bool>? keep,
        CancellationToken cancellationToken)
    {
        if (!transaction.SupportsSavepoints)
        {
            throw new InvalidOperationException("The provider does not support savepoints, so InTransactionAsync cannot join the current transaction.");
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        string savepoint = "sdk_tx_" + Interlocked.Increment(ref _savepointSequence).ToString(CultureInfo.InvariantCulture);
        await transaction.CreateSavepointAsync(savepoint, cancellationToken).ConfigureAwait(false);
        var checkpoint = ChangeTrackerCheckpoint.Capture(context);
        LibraryUnitStack stack = LibraryUnitStack.For(context);
        CommitHookFrame frame = stack.PushJoined();
        T value;
        bool kept = false;
        try
        {
            value = await work(cancellationToken).ConfigureAwait(false);
            if (keep is null || keep(value))
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.ReleaseSavepointAsync(savepoint, cancellationToken).ConfigureAwait(false);
                kept = true;
            }
        }
        catch
        {
            stack.Pop(frame);
            await TryAsync(async () =>
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
            }).ConfigureAwait(false);
            RestoreOrClear(context, checkpoint);
            throw;
        }
        if (kept)
        {
            stack.MoveToParent(frame);
            return value;
        }
        try
        {
            stack.Pop(frame);
            await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
            await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            RestoreOrClear(context, checkpoint);
        }
        return value;
    }

    private static async Task<T> RunUnprotectedAsync<T>(
        DbContext context, Func<CancellationToken, Task<T>> work, Func<T, bool>? keep, CancellationToken cancellationToken)
    {
        RefuseUnsavedChanges(context);
        var checkpoint = ChangeTrackerCheckpoint.Capture(context);
        LibraryUnitStack stack = LibraryUnitStack.For(context);
        CommitHookFrame frame = stack.PushOwned();
        CommitHook[] hooks = [];
        T value;
        bool kept = false;
        try
        {
            value = await work(cancellationToken).ConfigureAwait(false);
            if (keep is null || keep(value))
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                hooks = frame.Take(); // with no transaction, the save is the commit
                kept = true;
            }
        }
        catch
        {
            RestoreOrClear(context, checkpoint);
            throw;
        }
        finally
        {
            stack.Pop(frame);
        }
        if (!kept)
        {
            RestoreOrClear(context, checkpoint);
            return value;
        }
        await DbContextCommitHookExtensions.RunAsync(context, hooks).ConfigureAwait(false);
        return value;
    }

    private static void RefuseUnsavedChanges(DbContext context)
    {
        if (context.ChangeTracker.HasChanges())
        {
            throw new InvalidOperationException(
                "InTransactionAsync cannot start its own unit while the context has unsaved changes: call SaveChanges first or discard them, or a rollback would drop them.");
        }
    }

    private static void RestoreOrClear(DbContext context, ChangeTrackerCheckpoint checkpoint)
    {
        try
        {
            checkpoint.Restore();
        }
        catch (Exception exception)
        {
            context.ChangeTracker.Clear();
            LoggerFor(context).TrackerRestoreFailed(exception);
        }
    }

    internal static ILogger LoggerFor(DbContext context)
    {
        var factory = ((IInfrastructure<IServiceProvider>)context).Instance.GetService(typeof(ILoggerFactory)) as ILoggerFactory;
        return factory?.CreateLogger(typeof(DbContextTransactionExtensions).FullName!) ?? NullLogger.Instance;
    }

    /// <summary>The value a committed owned unit returns with the actions that now run, outside its execution strategy: a retry reruns the work, never an action.</summary>
    private readonly record struct OwnedOutcome<T>(T Value, CommitHook[] Hooks);

    private static async Task TryAsync(Func<Task> cleanup)
    {
        try
        {
            await cleanup().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The caller rethrows the original failure; a rollback that fails too only matters through it.
        }
    }
}
