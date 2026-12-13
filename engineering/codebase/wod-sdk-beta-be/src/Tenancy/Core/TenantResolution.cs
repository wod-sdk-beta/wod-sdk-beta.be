namespace WoD.Sdk.Beta.Be.Tenancy.Core;

/// <summary>The outcome of resolving the tenant for one request.</summary>
/// <param name="TenantId">The winning tenant id, or <see langword="null"/> when no enabled source carried one.</param>
/// <param name="Source">The source the winning id was read from.</param>
/// <param name="IsConflict">Whether another enabled source carried a different id than the authenticated claim.</param>
public sealed record TenantResolution(string? TenantId, TenantSource Source, bool IsConflict)
{
    /// <summary>Gets the resolution of a request that names no tenant.</summary>
    public static TenantResolution None { get; } = new(null, TenantSource.None, false);
}
