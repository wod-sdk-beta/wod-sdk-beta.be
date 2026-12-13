namespace WoD.Sdk.Beta.Be.Tenancy.Core;

/// <summary>Names the request source a resolved tenant id was read from.</summary>
public enum TenantSource
{
    /// <summary>No enabled source carried a tenant id.</summary>
    None,

    /// <summary>The authenticated user's tenant claim.</summary>
    Claim,

    /// <summary>The tenant route value.</summary>
    Route,

    /// <summary>The tenant request header.</summary>
    Header,

    /// <summary>The leading sub-domain label of the host.</summary>
    Subdomain,
}
