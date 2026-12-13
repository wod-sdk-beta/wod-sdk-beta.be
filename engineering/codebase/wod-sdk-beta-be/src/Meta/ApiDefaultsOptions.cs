using System.Reflection;

namespace WoD.Sdk.Beta.Be.Meta;

/// <summary>Holds configuration for <c>AddApiDefaults</c> / <c>UseApiDefaults</c>; every toggle defaults on.</summary>
public sealed record ApiDefaultsOptions
{
    /// <summary>OpenTelemetry service name. Defaults to the host's application name.</summary>
    public string? ServiceName { get; set; }

    /// <summary>Assemblies scanned for FluentValidation validators. Empty = skip validator registration.</summary>
    public IList<Assembly> ValidatorAssemblies { get; } = [];

    /// <summary>Allowed CORS origins for the default policy. Empty = CORS not registered.</summary>
    public IList<string> CorsOrigins { get; } = [];

    /// <summary>Export traces and metrics over OTLP (endpoint from config/env). Default on.</summary>
    public bool EnableOtlpExporters { get; set; } = true;

    /// <summary>Per-IP sliding-window rate limiting as the global limiter, chained with <c>RateLimits:GlobalPolicy</c>; the health and readiness paths are exempt. Default on.</summary>
    public bool EnableRateLimiting { get; set; } = true;

    /// <summary>Gets or sets the per-IP limit, window and extra exempt paths; null keeps 600 requests per 60 seconds.</summary>
    public Action<WoD.Sdk.Beta.Be.Web.RateLimit.PerIpRateLimitOptions>? PerIpRateLimit { get; set; }

    /// <summary>Output caching middleware and the named 60s default policy; an endpoint opts in with <c>CacheOutput()</c>, no response is cached otherwise. Default on.</summary>
    public bool EnableOutputCache { get; set; } = true;

    /// <summary>Brotli and Gzip response compression. Default on.</summary>
    public bool EnableResponseCompression { get; set; } = true;

    /// <summary>Map the OpenAPI document endpoint. <c>null</c> (default) = only on a local run (<c>Development</c> without <c>DEPLOY_ENVIRONMENT</c>); set <c>true</c>/<c>false</c> to force. Exposing the schema on a deployed host, deployed dev included, leaks API shape (OWASP API9).</summary>
    public bool? ExposeOpenApi { get; set; }

    /// <summary>Redirect HTTP requests to HTTPS (honors <c>X-Forwarded-Proto</c> behind the proxy-aware forwarded-headers middleware). Default on.</summary>
    public bool EnableHttpsRedirection { get; set; } = true;

    /// <summary>Host-header allowlist (host filtering). Empty (default) = allow any host; set to lock the app to known hostnames.</summary>
    public IList<string> AllowedHosts { get; } = [];

    /// <summary>Gets the proxy IP addresses whose forwarded headers are trusted, besides loopback.</summary>
    public IList<string> TrustedProxies { get; } = [];

    /// <summary>Gets the proxy networks, in CIDR notation, whose forwarded headers are trusted.</summary>
    public IList<string> TrustedNetworks { get; } = [];

    /// <summary>Gets or sets whether a response carries <c>Cross-Origin-Opener-Policy: same-origin</c>, which severs the <c>window.opener</c> handle of a cross-origin popup. Default on.</summary>
    public bool EnableCrossOriginOpenerPolicy { get; set; } = true;

    /// <summary>Gets or sets whether the opener policy is <c>same-origin-allow-popups</c>, which OAuth popups such as Google Identity Services need. Default off.</summary>
    public bool AllowCrossOriginOpenerPopups { get; set; }

    /// <summary>
    /// Gets or sets whether <c>Strict-Transport-Security</c> carries <c>includeSubDomains</c>, which pins every subdomain of the
    /// host to HTTPS for a year. Default off; opt in only when every subdomain serves HTTPS.
    /// </summary>
    public bool HstsIncludeSubDomains { get; set; }

    /// <summary>Gets or sets whether a response carries <c>Cross-Origin-Embedder-Policy: require-corp</c>, which blocks a cross-origin subresource that ships no CORP opt-in. Default on.</summary>
    public bool EnableCrossOriginEmbedderPolicy { get; set; } = true;

    /// <summary>Gets the path prefixes whose responses, static files included, other origins may embed (<c>Cross-Origin-Resource-Policy: cross-origin</c>).</summary>
    public IList<string> CrossOriginEmbeddingPaths { get; } = [];

    /// <summary>
    /// Gets or sets whether every <see cref="HttpClient"/> the host creates through <c>IHttpClientFactory</c> carries the SDK
    /// resilience pipeline (retry, circuit breaker, timeouts), through <c>ConfigureHttpClientDefaults</c>. Default off: a client
    /// keeps its own handlers until the host opts in.
    /// </summary>
    /// <remarks>
    /// A client's own SDK resilience replaces the defaults instead of stacking on them: <c>AddSdkResilience</c>, <c>AddSdkHedging</c>
    /// and <c>AddResilientClient</c> remove every resilience handler already on the client before they add theirs. Those helpers
    /// are not meant to be chained on one client: the last one wins. A client that adds <c>AddStandardResilienceHandler</c> directly
    /// must call <c>RemoveAllResilienceHandlers()</c> first (<c>[Experimental]</c>, diagnostic <c>EXTEXP0001</c>), or its retries
    /// multiply with the defaults' (4 x 4 = 16 attempts against an always-failing server).
    /// </remarks>
    public bool OutboundHttpDefaults { get; set; }

    /// <summary>Liveness endpoint path. Default <c>/health</c>.</summary>
    public string HealthEndpointPath { get; set; } = "/health";

    /// <summary>
    /// Readiness endpoint path: it reports only the checks tagged <see cref="ReadinessTag"/>, and the liveness endpoint
    /// then skips them, so a host whose database is down stays alive but leaves the rollout waiting.
    /// <see langword="null"/> (default) maps no readiness endpoint and keeps every check on the liveness endpoint.
    /// </summary>
    public string? ReadinessEndpointPath { get; set; }

    /// <summary>
    /// Gets the request paths tracing leaves out, each with everything beneath it, besides <see cref="HealthEndpointPath"/> and
    /// <see cref="ReadinessEndpointPath"/>, which are always left out (the default is those two and nothing more). Add a probe
    /// path of the product's own, such as <c>/api/system/status</c>.
    /// </summary>
    public IList<string> TracingExcludedPaths { get; } = [];

    /// <summary>The tag that marks a readiness check. Default <c>ready</c>, the tag <c>AddDatabaseReadinessCheck</c> gives.</summary>
    public string ReadinessTag { get; set; } = "ready";

    /// <summary>
    /// Code configuration for the validation module (translation and friends); the host section <c>Validation</c> is
    /// applied after it.
    /// </summary>
    public Action<WoD.Sdk.Beta.Be.Foundation.Validation.ValidationOptions>? Validation { get; set; }

    /// <summary>
    /// Serves a single-page app from the host when set: its bundle inside the pipeline — behind the secure headers and
    /// compression, before routing — and its fallback documents. <c>null</c> (default) serves no app.
    /// </summary>
    public Action<WoD.Sdk.Beta.Be.Web.Hosting.SpaHostingOptions>? SpaHosting { get; set; }
}
