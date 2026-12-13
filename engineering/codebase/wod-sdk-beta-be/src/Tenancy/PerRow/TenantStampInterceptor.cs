using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using WoD.Sdk.Beta.Be.Data.Abstractions;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Tenancy.PerRow;

/// <summary>
/// Stamps the current tenant id onto newly-inserted <see cref="IHasTenant{TTenantId}">IHasTenant&lt;string&gt;</see>
/// entities and scopes updates and deletes to the current tenant without reading the stored row: it sets the
/// original value of <c>TenantId</c> (a concurrency token, see <c>ApplyTenantFilter</c>) to the current tenant, so the
/// <c>UPDATE</c> or <c>DELETE</c> carries <c>WHERE tenant_id = @current</c> and a row of another tenant raises
/// <see cref="DbUpdateConcurrencyException"/>. With no tenant in scope the writes are explicit system operations and
/// pass untouched, unless <see cref="TenancyConventionOptions.RequireTenant"/> is on, which makes them throw.
/// One synchronous core serves both save paths.
/// </summary>
public sealed class TenantStampInterceptor : SaveChangesInterceptor
{
    private const string TenantProperty = nameof(IHasTenant<string>.TenantId);

    private readonly ITenantContext _tenantContext;
    private readonly bool _requireTenant;

    /// <summary>Creates the interceptor.</summary>
    /// <param name="tenantContext">The ambient tenant context supplying the current tenant id.</param>
    /// <param name="options">The tenancy options; <see langword="null"/> keeps <see cref="TenancyConventionOptions.RequireTenant"/> off.</param>
    public TenantStampInterceptor(ITenantContext tenantContext, TenancyConventionOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(tenantContext);
        _tenantContext = tenantContext;
        _requireTenant = options?.RequireTenant ?? false;
    }

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Enforce(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Enforce(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Enforce(DbContext? context)
    {
        if (context is null) return;

        var tenantId = _tenantContext.TenantId;
        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Entity is not IHasTenant<string> tenanted
                || entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
                continue;

            if (tenantId is null)
            {
                if (_requireTenant)
                {
                    throw new InvalidOperationException(
                        $"Cannot write '{entry.Metadata.ClrType.Name}' without a tenant: TenancyConventionOptions.RequireTenant is on and no tenant is in scope.");
                }

                continue;
            }

            if (entry.State == EntityState.Added)
                tenanted.TenantId = tenantId;
            else
                ScopeToTenant(entry, tenantId);
        }
    }

    private static void ScopeToTenant(EntityEntry entry, string tenantId)
    {
        var property = entry.Property(TenantProperty);
        if (!property.Metadata.IsConcurrencyToken)
        {
            throw new InvalidOperationException(
                $"Cannot write '{entry.Metadata.ClrType.Name}' for tenant '{tenantId}': {TenantProperty} is not a concurrency token in the model. Call ApplyTenantFilter(...) in OnModelCreating.");
        }

        property.OriginalValue = tenantId;

        // A TenantId a caller changed on an update is never written: unmodifying the property makes EF restore its current
        // value to the original (the scope tenant), so the tracked entity shows the scope tenant after the save as well.
        if (entry.State == EntityState.Modified) property.IsModified = false;
    }
}
