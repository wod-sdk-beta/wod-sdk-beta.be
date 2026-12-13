namespace WoD.Sdk.Beta.Be.Tenancy.Core;

/// <summary>Accesses a fixed set of tenants in process memory; ids compare ordinally (case-sensitive), as everywhere in tenancy.</summary>
public sealed class InMemoryTenantRepository : ITenantRepository
{
    private readonly IReadOnlyDictionary<string, TenantInfo> _tenants;

    /// <summary>Creates the store from a known set of tenants.</summary>
    /// <param name="tenants">The tenants to index by id.</param>
    public InMemoryTenantRepository(IEnumerable<TenantInfo> tenants)
    {
        ArgumentNullException.ThrowIfNull(tenants);
        _tenants = tenants.ToDictionary(tenant => tenant.Id, StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public ValueTask<TenantInfo?> FindAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
        return ValueTask.FromResult(_tenants.GetValueOrDefault(tenantId));
    }
}
