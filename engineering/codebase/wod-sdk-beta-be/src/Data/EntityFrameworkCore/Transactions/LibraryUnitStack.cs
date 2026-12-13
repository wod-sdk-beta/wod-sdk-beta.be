using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;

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
        return Push(new CommitHookFrame { Foreign = false });
    }

    /// <summary>Opens the frame of a unit that joins a transaction no data session owns: a child of the parent frame, or a foreign frame.</summary>
    /// <remarks>
    ///   A transaction a session owns never gets a frame: its joined units are session units, and the session holds their actions.
    ///   A joined unit with no parent frame found its transaction begun by hand, so its commit cannot be observed.
    /// </remarks>
    internal CommitHookFrame PushJoined()
    {
        CommitHookFrame? parent = Top;
        return Push(new CommitHookFrame { Foreign = parent?.Foreign ?? true });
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

    /// <summary>Closes a kept joined unit's frame and hands its actions to the parent frame.</summary>
    /// <remarks>A joined frame with no parent is foreign, and a foreign frame refuses registrations, so it holds nothing to hand over.</remarks>
    internal void MoveToParent(CommitHookFrame frame)
    {
        lock (_gate)
        {
            _frames.Remove(frame);
            CommitHook[] hooks = [.. frame.Hooks];
            frame.Hooks.Clear();
            if (_frames.Count > 0)
            {
                _frames[^1].Hooks.AddRange(hooks);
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
