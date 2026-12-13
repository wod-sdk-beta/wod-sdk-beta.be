# Context transactions

> One atomic unit of work for library code: it joins the current transaction through a savepoint, or begins its own.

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
- Both compose: inside an open session unit the helper takes a savepoint, because a savepoint never replaces `CurrentTransaction`.
- It replaces the hand-rolled "join `CurrentTransaction` if one exists, else begin one, skip on non-relational" pattern.

## Behaviour

| Context state | Behaviour |
|---|---|
| ambient `TransactionScope`, relational | throws `InvalidOperationException` before anything runs, like `IDataSession` |
| no current transaction | refuses to start while the context has unsaved changes; else owns one, inside the context's execution strategy: capture, begin, work; keep: `SaveChanges` and commit; discard: roll back and detach the work, return the value; exception: roll back (a failing rollback is swallowed), detach, rethrow |
| current transaction | joins: no savepoint support throws; else `SaveChanges` flushes the caller's pending changes, then `sdk_tx_{n}`; keep: `SaveChanges` and release; discard: roll back to the savepoint, release, detach, return the value; exception: the same rollback with its failure swallowed, detach, rethrow |
| non-relational | refuses to start while the context has unsaved changes; else runs unprotected: keep: `SaveChanges`; discard or exception: detach the work (rethrow on exception) |

- `keep` reads the value: null keeps every value, a false keep rolls back and still returns the value (a failed step reported as a value).
- A unit that owns its transaction refuses to start while `ChangeTracker.HasChanges()` is true: it throws `InvalidOperationException` before `work` runs, naming `SaveChanges` and discarding. A rollback, or a retry under a retrying strategy, would otherwise detach the caller's pending entities and commit without them. The refusal comes before the execution strategy, so it never retries. The non-relational path refuses alike.
- When joining, the caller's pending changes are flushed into the outer transaction first, so they survive the savepoint rollback.
- A retrying execution strategy reruns the whole owned unit, so `work` must be repeatable. A joined unit never retries.
- Rollback detaches through a [tracker checkpoint](../Tracking/tracking.md): only the entities the work touched, so the caller's other entities stay tracked. Reload the detached ones before further writes.
- If the tracker restore itself fails, the tracker is cleared and event 3305 is logged; the original exception, or the discarded value, still reaches the caller.
- Savepoint names `sdk_tx_{n}` never collide with the session's `sdk_unit_{n}`.
- A failing rollback on the discard path propagates, after the detach has run: a failing savepoint rollback also leaves the outer transaction unusable.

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
| inside `InTransactionAsync` | queued in the innermost unit. Owned unit, keep: commit, then the actions run after the execution strategy returns, so a strategy retry can never rerun an action. Joined unit, keep: the actions move to the parent unit, or, when the transaction belongs to an open `IDataSession` unit, each is forwarded to `IDataSession.OnCommittedAsync`. Discard or exception: the unit's actions are dropped |
| inside an open `IDataSession` unit on the same context, no library unit between | forwarded to `IDataSession.OnCommittedAsync` |
| no transaction | runs at once, like an idle session |
| a transaction begun outside the SDK, by hand or under a joined unit | throws `InvalidOperationException`: its commit cannot be observed, so the action would never run or run too soon |

- Only a commit runs an action. A kept nested unit whose outer unit is discarded, a failed unit and an uncertain commit (the commit call threw) all drop the actions; so does an abandoned session unit for the actions forwarded to it.
- The non-relational path has no transaction: its actions run after the unit's `SaveChanges`.
- An owned unit's actions run outside its execution strategy for one reason: a retrying strategy reruns `work` for each attempt, each with a fresh queue, and must never rerun an action. A failed attempt's actions are dropped with it; only the committed attempt's actions run, once.
- A session unit opened inside a joined library unit takes the actions registered while it is the current unit; its abandon drops them, though the library unit and the session root keep. The same holds for a kept library unit nested inside that session unit.
  The reverse is a known limit: a session unit that completes inside a library unit hands its actions to its parent session unit, so a library unit that is then discarded does not drop them.
- Each action runs with its own timeout (the `DataSessionOptions` default, five seconds) and never receives the unit's token. A failure or a timeout is logged as event 3306 and never thrown; the next action still runs. An action that outlives its timeout keeps running, and its later failure is logged too.
- A repeated `dedupKey` keeps the shallowest surviving registration; a registration inside a discarded unit does not hold its key.
- The queue belongs to the context, not to the async flow: two contexts running units at once never share actions, and a context runs one unit at a time like any `DbContext`.
- Actions are in-process notifications without crash durability or cross-resource atomicity; write them idempotent, honoring their token. Durable external effects belong in the transactional outbox.
