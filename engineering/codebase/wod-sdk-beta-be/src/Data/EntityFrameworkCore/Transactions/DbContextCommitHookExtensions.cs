using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Data.Sessions;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Transactions;

/// <summary>Defers work until the transaction of a library data unit commits.</summary>
/// <remarks>Described in <c>Data/EntityFrameworkCore/Transactions/transactions.md</c>.</remarks>
public static class DbContextCommitHookExtensions
{
    /// <summary>Runs <paramref name="action"/> after the transaction the context's current unit belongs to commits.</summary>
    /// <param name="context">The context whose unit the action waits for.</param>
    /// <param name="action">An idempotent callback honoring its own cancellation token.</param>
    /// <param name="dedupKey">An optional key; a repeated key keeps the shallowest surviving registration.</param>
    /// <remarks>
    ///   - inside <c>InTransactionAsync</c>: queued in the innermost unit; a kept joined unit moves its actions to the parent, a discarded one drops them
    ///   - a session unit opened inside such a unit takes the actions registered while it is the current unit, so its abandon drops them
    ///   - inside an open <see cref="IDataSession"/> unit on the same context: forwarded to <see cref="IDataSession.OnCommittedAsync"/>
    ///   - no transaction: runs at once
    ///   - each action runs with its own timeout; a failure is logged, never thrown; an uncertain commit discards the actions
    /// </remarks>
    /// <exception cref="InvalidOperationException">The context's transaction was begun outside the SDK, whose commit cannot be observed.</exception>
    public static ValueTask OnCommittedAsync(
        this DbContext context,
        Func<CancellationToken, ValueTask> action,
        string? dedupKey = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(action);

        if (LibraryUnitStack.TryGet(context, out LibraryUnitStack? stack) && stack.Top is { } frame)
        {
            if (frame.Foreign)
            {
                throw Unobservable();
            }
            if (frame.Session is { } session && session.Depth > frame.SessionDepth)
            {
                return session.OnCommittedAsync(action, dedupKey); // a session unit opened inside this unit owns the action: its abandon drops it
            }
            stack.Register(action, dedupKey);
            return ValueTask.CompletedTask;
        }
        if (DataSessionOwners.TryGet(context, out IDataSession? owner))
        {
            return owner.OnCommittedAsync(action, dedupKey);
        }
        if (context.Database.IsRelational() && context.Database.CurrentTransaction is not null)
        {
            throw Unobservable();
        }
        return RunAsync(context, [new CommitHook(action, dedupKey)]);
    }

    /// <summary>Runs the actions one after another, each with its own timeout; a failure is logged as event 3306 and never thrown.</summary>
    internal static async ValueTask RunAsync(DbContext context, IReadOnlyList<CommitHook> actions)
    {
        ILogger logger = DbContextTransactionExtensions.LoggerFor(context);
        for (int index = 0; index < actions.Count; index++)
        {
            using var budget = new CancellationTokenSource(DataSessionOptions.DefaultHookTimeout);
            Task? running = null;
            try
            {
                budget.Token.ThrowIfCancellationRequested();
                running = actions[index].Action(budget.Token).AsTask();
                await running.WaitAsync(budget.Token).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                logger.LibraryUnitHookFailed(exception, index, actions.Count);
                ObserveAbandoned(logger, running, index, actions.Count);
            }
        }
    }

    /// <summary>An action that outlived its timeout keeps running; log its eventual failure so it is never lost.</summary>
    private static void ObserveAbandoned(ILogger logger, Task? running, int index, int total)
    {
        if (running is null || running.IsCompleted)
        {
            return;
        }
        _ = running.ContinueWith(
            task => logger.LibraryUnitHookFailed(task.Exception!.GetBaseException(), index, total),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static InvalidOperationException Unobservable()
    {
        return new InvalidOperationException(
            "The context's transaction was begun outside the SDK, so its commit cannot be observed: begin it with InTransactionAsync or an IDataSession unit.");
    }
}
