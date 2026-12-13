using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using WoD.Sdk.Beta.Be.Data.Sessions;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.Transactions;

/// <summary>Holds the commit-hook frames of the library units open on one context, innermost last.</summary>
/// <remarks>
///   Keyed by context, never by async flow: a context runs one unit at a time, so two contexts running units at once
///   keep separate stacks, and a hook that runs after the commit sees a stack that is already empty.
/// </remarks>
internal sealed class LibraryUnitStack
{
    private static readonly ConditionalWeakTable<DbContext, LibraryUnitStack> Stacks = new();
    private readonly List<CommitHookFrame> _frames = [];
    private readonly object _gate = new();

    internal static LibraryUnitStack For(DbContext context)
    {
        return Stacks.GetValue(context, static _ => new LibraryUnitStack());
    }

    internal static bool TryGet(DbContext context, out LibraryUnitStack stack)
    {
        return Stacks.TryGetValue(context, out stack!);
    }

    /// <summary>Gets the innermost open frame, or null when no library unit is open.</summary>
    internal CommitHookFrame? Top
    {
        get
        {
            lock (_gate)
            {
                return _frames.Count == 0 ? null : _frames[^1];
            }
        }
    }

    /// <summary>Opens the frame of a unit that owns its transaction, or has none (a non-relational provider).</summary>
    internal CommitHookFrame PushOwned()
    {
        return Push(new CommitHookFrame { Foreign = false, Session = null, SessionDepth = 0 });
    }

    /// <summary>Opens the frame of a unit that joins the current transaction: its parent frame, the session that owns it, or a transaction begun by hand.</summary>
    /// <remarks>Notes the session's depth now, so a session unit opened inside this unit later shows as deeper than the frame.</remarks>
    internal CommitHookFrame PushJoined(DbContext context)
    {
        CommitHookFrame? parent = Top;
        if (parent is not null)
        {
            return Push(new CommitHookFrame { Foreign = parent.Foreign, Session = parent.Session, SessionDepth = parent.Session?.Depth ?? 0 });
        }
        return DataSessionOwners.TryGet(context, out IDataSession? session)
            ? Push(new CommitHookFrame { Foreign = false, Session = session, SessionDepth = session.Depth })
            : Push(new CommitHookFrame { Foreign = true, Session = null, SessionDepth = 0 });
    }

    /// <summary>Queues an action in the innermost frame unless a frame already holds the key.</summary>
    internal void Register(Func<CancellationToken, ValueTask> action, string? dedupKey)
    {
        lock (_gate)
        {
            if (dedupKey is not null && _frames.Any(frame => frame.Hooks.Any(hook => hook.Key == dedupKey)))
            {
                return; // the earlier registration is the shallowest one still alive
            }
            _frames[^1].Hooks.Add(new CommitHook(action, dedupKey));
        }
    }

    /// <summary>Closes <paramref name="frame"/>, dropping whatever it still holds.</summary>
    internal void Pop(CommitHookFrame frame)
    {
        lock (_gate)
        {
            _frames.Remove(frame);
        }
    }

    /// <summary>Closes a kept joined unit's frame and hands its actions to the parent frame, or to the session unit that now encloses it.</summary>
    /// <remarks>
    ///   The session takes them when no parent frame is left, or when a session unit was opened between the parent and this frame:
    ///   that unit's abandon must drop them, and a parent frame knows nothing of it.
    /// </remarks>
    internal async ValueTask MoveToParentAsync(CommitHookFrame frame)
    {
        CommitHook[] hooks;
        IDataSession? forwardTo = null;
        lock (_gate)
        {
            _frames.Remove(frame);
            hooks = [.. frame.Hooks];
            frame.Hooks.Clear();
            CommitHookFrame? parent = _frames.Count == 0 ? null : _frames[^1];
            if (parent is not null && frame.SessionDepth <= parent.SessionDepth)
            {
                parent.Hooks.AddRange(hooks);
            }
            else
            {
                forwardTo = frame.Session;
            }
        }
        if (forwardTo is not null)
        {
            foreach (CommitHook hook in hooks)
            {
                await forwardTo.OnCommittedAsync(hook.Action, hook.Key).ConfigureAwait(false);
            }
        }
    }

    private CommitHookFrame Push(CommitHookFrame frame)
    {
        lock (_gate)
        {
            _frames.Add(frame);
        }
        return frame;
    }
}

/// <summary>One library unit's queued commit actions.</summary>
internal sealed class CommitHookFrame
{
    /// <summary>Gets a value indicating whether the transaction was begun outside the SDK, so its commit cannot be observed.</summary>
    internal required bool Foreign { get; init; }

    /// <summary>Gets the data session that owns the transaction this frame's root joined, if any.</summary>
    internal required IDataSession? Session { get; init; }

    /// <summary>Gets the session's depth when this frame opened; a deeper session now means a session unit was opened inside this unit.</summary>
    internal required int SessionDepth { get; init; }

    internal List<CommitHook> Hooks { get; } = [];

    /// <summary>Empties the frame and returns its actions in registration order.</summary>
    internal CommitHook[] Take()
    {
        CommitHook[] taken = [.. Hooks];
        Hooks.Clear();
        return taken;
    }
}

/// <summary>One queued action and its optional deduplication key.</summary>
internal readonly record struct CommitHook(Func<CancellationToken, ValueTask> Action, string? Key);
