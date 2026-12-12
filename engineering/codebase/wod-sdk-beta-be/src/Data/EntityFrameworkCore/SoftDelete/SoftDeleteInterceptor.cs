using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Identity.CurrentUser;

namespace WoD.Sdk.Beta.Be.Data.EntityFrameworkCore.SoftDelete;

/// <summary>Rewrites a delete into a soft-delete for <see cref="IDeletedTimeAuditable"/> entities — sets <c>DeletedAt</c> and (when an actor is resolved) <c>DeletedBy</c>, and clears <c>DeletedBy</c> together with <c>DeletedAt</c> on restore.</summary>
public sealed class SoftDeleteInterceptor : SaveChangesInterceptor
{
    private readonly TimeProvider _timeProvider;
    private readonly ICurrentUserService? _currentUser;

    /// <summary>Initializes a new instance of the <see cref="SoftDeleteInterceptor"/> class.</summary>
    /// <param name="timeProvider">The clock used for the <c>DeletedAt</c> timestamp; falls back to the system clock when null.</param>
    /// <param name="currentUser">The service resolving the current actor id for <c>DeletedBy</c> stamping.</param>
    public SoftDeleteInterceptor(TimeProvider timeProvider, ICurrentUserService? currentUser = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Soften(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Soften(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Soften(DbContext? context)
    {
        if (context is null) return;

        var now = _timeProvider.GetUtcNow();
        var actorId = _currentUser?.Id;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Entity is not IDeletedTimeAuditable deletable) continue;

            if (entry.State == EntityState.Modified)
            {
                ClearDeletedByOnRestore(entry, deletable);
                continue;
            }

            if (entry.State != EntityState.Deleted) continue;

            entry.State = EntityState.Modified;
            deletable.DeletedAt = now;

            if (actorId is not null && entry.Entity is IDeletedActorAuditable<Guid> deletedBy)
                deletedBy.DeletedBy = actorId.Value;

            // EF marks the aggregate's owned types Deleted alongside the parent; keep them Modified so their rows persist.
            foreach (var reference in entry.References)
                if (reference.TargetEntry is { State: EntityState.Deleted } owned && owned.Metadata.IsOwned())
                    owned.State = EntityState.Modified;

            foreach (var collection in entry.Collections.Where(collection => collection.Metadata.TargetEntityType.IsOwned()))
                foreach (var item in collection.CurrentValue?.Cast<object>() ?? [])
                    if (context.Entry(item) is { State: EntityState.Deleted } ownedItem)
                        ownedItem.State = EntityState.Modified;
        }
    }

    // A restore sets DeletedAt back to null; DeletedBy leaves with it, because a live row has no deleter.
    private static void ClearDeletedByOnRestore(EntityEntry entry, IDeletedTimeAuditable deletable)
    {
        if (deletable.DeletedAt is not null || !entry.Property(nameof(IDeletedTimeAuditable.DeletedAt)).IsModified) return;
        if (!HasDeletedActor(entry.Entity.GetType())) return;

        entry.Property(nameof(IDeletedActorAuditable<Guid>.DeletedBy)).CurrentValue = null;
    }

    private static bool HasDeletedActor(Type entityType) =>
        entityType.GetInterfaces().Any(contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IDeletedActorAuditable<>));
}
