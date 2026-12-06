using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WoW.Two.Sdk.Beta.Be.Data.Abstractions;
using WoW.Two.Sdk.Beta.Be.Identity.CurrentUser;

namespace WoW.Two.Sdk.Beta.Be.Data.EntityFrameworkCore.Audit;

/// <summary>Stamps the created and updated time and actor fields on entities implementing the time and actor audit traits.</summary>
public sealed class AuditInterceptor : SaveChangesInterceptor
{
    private readonly TimeProvider _timeProvider;
    private readonly ICurrentUserService? _currentUser;

    /// <summary>Initializes a new instance of the <see cref="AuditInterceptor"/> class.</summary>
    /// <param name="timeProvider">The clock used for audit timestamps; falls back to the system clock when null.</param>
    /// <param name="currentUser">The service resolving the current actor id for <c>CreatedBy</c> and <c>UpdatedBy</c> stamping.</param>
    public AuditInterceptor(TimeProvider timeProvider, ICurrentUserService? currentUser = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(
        DbContextEventData eventData,
        InterceptionResult<int> result)
    {
        Stamp(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Stamp(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Stamp(DbContext? context)
    {
        if (context is null) return;

        var now = _timeProvider.GetUtcNow();
        var actorId = _currentUser?.Id;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified)) continue;

            StampTimestamps(entry, now);
            StampActorIds(entry, actorId);
        }
    }

    private static void StampTimestamps(EntityEntry entry, DateTimeOffset now)
    {
        if (entry.State == EntityState.Added)
        {
            if (entry.Entity is ICreatedTimeAuditable created && created.CreatedAt == default)
                created.CreatedAt = now;

            if (entry.Entity is IUpdatedTimeAuditable updated && updated.UpdatedAt == default)
                updated.UpdatedAt = now;
        }
        else
        {
            if (entry.Entity is IUpdatedTimeAuditable updated)
                updated.UpdatedAt = now;

            // Preserve CreatedAt — never overwrite on update.
            if (entry.Entity is ICreatedTimeAuditable)
                entry.Property(nameof(ICreatedTimeAuditable.CreatedAt)).IsModified = false;
        }
    }

    private static void StampActorIds(EntityEntry entry, Guid? actorId)
    {
        if (actorId is null) return;

        var id = actorId.Value;

        if (entry.State == EntityState.Added)
        {
            if (entry.Entity is ICreatedActorAuditable<Guid> createdBy && createdBy.CreatedBy == default)
                createdBy.CreatedBy = id;

            if (entry.Entity is IUpdatedActorAuditable<Guid> updatedBy)
                updatedBy.UpdatedBy = id;
        }
        else
        {
            if (entry.Entity is IUpdatedActorAuditable<Guid> updatedBy)
                updatedBy.UpdatedBy = id;

            // Preserve CreatedBy — never overwrite on update.
            if (entry.Entity is ICreatedActorAuditable<Guid>)
                entry.Property(nameof(ICreatedActorAuditable<Guid>.CreatedBy)).IsModified = false;
        }
    }
}
