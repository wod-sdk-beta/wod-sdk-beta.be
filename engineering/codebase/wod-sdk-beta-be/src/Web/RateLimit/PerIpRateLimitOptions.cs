namespace WoD.Sdk.Beta.Be.Web.RateLimit;

/// <summary>Holds the per-IP sliding-window limit <c>AddPerIpSlidingWindowRateLimit</c> applies to every request.</summary>
public sealed record PerIpRateLimitOptions
{
    /// <summary>Gets or sets the requests one client IP may make per window. Default 600.</summary>
    public int PermitLimit { get; set; } = 600;

    /// <summary>Gets or sets the window length. Default 60 seconds.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Gets or sets how many segments the window slides in. Default 6.</summary>
    public int SegmentsPerWindow { get; set; } = 6;

    /// <summary>Gets the path prefixes the limiter skips, such as the health and readiness probes.</summary>
    public IList<string> ExemptPaths { get; } = [];
}
