# Context transactions

> One atomic unit of work for library code: it joins the current transaction through a savepoint (or, under a data session, as a session unit), or begins its own.

```csharp
var redeemed = await db.InTransactionAsync(
    async token =>
    {
        db.Redemptions.Add(redemption);
        await db.SaveChangesAsync(token);
        return await ApplyStepsAsync(db, token);
    },
    keep: result => result.Succeeded,
    cancellationToken);
```

## When to use it

- Library code that cannot rely on the host: a host may not call `AddDataSession`, may use a non-relational provider in tests, or may already hold a transaction.
- Use `IDataSession` for the host's own request boundary; it owns the transaction, rejects an existing one and settles once per scope.
- Both compose as one tree: inside an open session unit the helper runs as a unit of that session (`IDataSession.BeginAsync`, settled through `CompleteAsync` or `AbandonAsync`), so hooks, savepoints, tracker checkpoints and dedup are the session's own.
- It replaces the hand-rolled "join `CurrentTransaction` if one exists, else begin one, skip on non-relational" pattern.

## Behaviour

| Context state | Behaviour |
|---|---|
| ambient `TransactionScope`, relational | throws `InvalidOperationException` before anything runs, like `IDataSession` |
| no current transaction | refuses to start while the context has unsaved changes; else owns one, inside the context's execution strategy: capture, begin, work; keep: `SaveChanges` and commit; discard: roll back and detach the work, return the value; exception: roll back (a failing rollback is swallowed), detach, rethrow |
| current transaction a data session owns | runs as a session unit: `session.BeginAsync` (flushes the caller's pending changes, savepoint `sdk_unit_{n}`, tracker checkpoint); keep: `CompleteAsync`; discard: `AbandonAsync` (a failing rollback propagates, faults the session, and the unit is then disposed, which rolls the whole transaction back); exception, or a failed completion: `AbandonAsync` with its failure swallowed, and the unit disposed when it failed, rethrow |
| current transaction begun by hand, or by an owned library unit | joins: no savepoint support throws; else `SaveChanges` flushes the caller's pending changes, then `sdk_tx_{n}`; keep: `SaveChanges` and release; discard: roll back to the savepoint, release, detach, return the value; exception: the same rollback with its failure swallowed, detach, rethrow |
| non-relational | refuses to start while the context has unsaved changes; else runs unprotected: keep: `SaveChanges`; discard or exception: detach the work (rethrow on exception) |

- `keep` reads the value: null keeps every value, a false keep rolls back and still returns the value (a failed step reported as a value).
- A unit that owns its transaction refuses to start while `ChangeTracker.HasChanges()` is true: it throws `InvalidOperationException` before `work` runs, naming `SaveChanges` and discarding. A rollback, or a retry under a retrying strategy, would otherwise detach the caller's pending entities and commit without them. The refusal comes before the execution strategy, so it never retries. The non-relational path refuses alike.
- When joining, the caller's pending changes are flushed into the outer transaction first, so they survive the savepoint rollback.
- A retrying execution strategy reruns the whole owned unit, so `work` must be repeatable. A joined unit never retries.
- Rollback detaches through a [tracker checkpoint](../Tracking/tracking.md): only the entities the work touched, so the caller's other entities stay tracked. Reload the detached ones before further writes.
- If the tracker restore itself fails, the tracker is cleared and event 3305 is logged; the original exception, or the discarded value, still reaches the caller.
- Savepoint names `sdk_tx_{n}` (units joined without a session) never collide with the session's `sdk_unit_{n}`, which a unit under a session takes.
- A failing rollback on the discard path propagates, after the detach has run: a failing savepoint rollback also leaves the outer transaction unusable. Under a session the same failure faults the session, and the unit is then disposed before the call throws: a faulted session answers that with a rollback of the whole transaction, so the unit leaves the session's stack, the session ends `RolledBack` at `Depth` 0, and the root unit settles without error, as it does after a plain session unit fails the same way.

## Under a data session

A joined unit whose transaction an open `IDataSession` owns is a session unit. The session's rules apply to it:

- **Depth limit.** It counts toward `DataSessionOptions.MaxDepth` (the root counts too) and shows in `IDataSession.Depth`; past the limit it throws `InvalidOperationException` before `work` runs. A session unit or another library unit opened inside it counts the same way.
- **Connection lease.** It refuses to open, and to settle, while a `DataConnectionLease` from `IDataSession.OpenConnectionAsync` is open; dispose the lease first.
- **Faulted session.** A faulted, committed or rolled-back session refuses the unit like any session unit.
- **Rollback actions.** `IDataSession.OnRolledBack` registered inside it runs when the unit discards or throws; a kept unit hands them to its parent unit.
- **Left open.** A session unit still open when `work` returns makes the library unit throw ("Data units must settle in reverse opening order"), instead of rolling back past it. The library unit stays open then: abandon the leaked unit, or dispose the session's scope, which rolls the transaction back.
- **Settled once.** `work` is never retried (a session refuses a retrying execution strategy), and the unit settles through `CompleteAsync` or `AbandonAsync` before `InTransactionAsync` returns or throws. When the savepoint rollback fails, the unit's disposal ends the transaction instead (see above), so the unit still leaves the stack and the caller gets the original error (the rollback's own error on a discard). Only a failing whole-transaction rollback, or a leaked inner unit (see "Left open"), leaves the unit open until the session's scope is disposed.

## Commit hooks

`context.OnCommittedAsync(action, dedupKey)` defers work, such as a send or a cache eviction, until the transaction the context's current unit belongs to commits.

```csharp
await db.InTransactionAsync(async token =>
{
    db.Codes.Add(code);
    await db.SaveChangesAsync(token);
    await db.OnCommittedAsync(sendToken => channel.SendAsync(code, sendToken), dedupKey: code.Id.ToString());
});
```

| Context state | Behaviour |
|---|---|
| inside `InTransactionAsync` that owns its transaction, or joins one that does | queued in the innermost unit. Owned unit, keep: commit, then the actions run after the execution strategy returns, so a strategy retry can never rerun an action. Joined unit, keep: the actions move to the parent unit. Discard or exception: the unit's actions are dropped |
| inside an open `IDataSession` unit on the same context, including a joined `InTransactionAsync` unit | queued by `IDataSession.OnCommittedAsync` in the innermost session unit. Keep: the actions move to the parent session unit. Discard or exception: the unit's session abandon drops them |
| no transaction | runs at once, like an idle session |
| a transaction begun outside the SDK, by hand or under a joined unit | throws `InvalidOperationException`: its commit cannot be observed, so the action would never run or run too soon |

- Only a commit runs an action. A kept nested unit whose outer unit is discarded, a failed unit and an uncertain commit (the commit call threw) all drop the actions; so does an abandoned session unit, and so does a library unit under a session that discards or throws, for the actions it holds.
- The non-relational path has no transaction: its actions run after the unit's `SaveChanges`.
- An owned unit's actions run outside its execution strategy for one reason: a retrying strategy reruns `work` for each attempt, each with a fresh queue, and must never rerun an action. A failed attempt's actions are dropped with it; only the committed attempt's actions run, once.
- Under a session the units form one tree: a session unit opened inside a library unit takes the actions registered while it is the current unit, and an abandon drops them, though the unit around it and the session root keep. The reverse holds too: a session unit that completes inside a library unit hands its actions to that library unit, so a library unit that is then discarded or throws drops them.
- Each action runs with its own timeout (the `DataSessionOptions` default, five seconds) and never receives the unit's token. A failure or a timeout is logged as event 3306 and never thrown; the next action still runs. An action that outlives its timeout keeps running, and its later failure is logged too.
- A repeated `dedupKey` keeps the shallowest surviving registration; a registration inside a discarded unit does not hold its key.
- The queue belongs to the context, not to the async flow: two contexts running units at once never share actions, and a context runs one unit at a time like any `DbContext`.
- Actions are in-process notifications without crash durability or cross-resource atomicity; write them idempotent, honoring their token. Durable external effects belong in the transactional outbox.
