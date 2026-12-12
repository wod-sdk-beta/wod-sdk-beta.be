# WoD.Sdk.Beta.Be.Web.RateLimit

> Conventional `Microsoft.AspNetCore.RateLimiting` policy — sliding window, per-IP, 600 req/min default.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Web.RateLimit
```

## Usage

```csharp
builder.Services.AddPerIpSlidingWindowRateLimit();

var app = builder.Build();
app.UseRateLimiter();

// Apply to all endpoints
app.MapGroup("/api").RequireRateLimiting(RateLimitServiceCollectionExtensions.DefaultPolicyName);
```

## Policies from configuration

`AddApiDefaults` also adds every policy declared under `RateLimits` — no code change beyond `RequireRateLimiting(name)`:

```jsonc
"RateLimits": {
  "Policies": {
    "login": { "PermitLimit": 5, "Window": "00:01:00", "Algorithm": "FixedWindow", "PartitionBy": "Ip" },
    "api":   { "PermitLimit": 600, "Window": "00:01:00", "PartitionBy": "User" }
  },
  "GlobalPolicy": "api"                   // optional: applies to every request
}
```

- Algorithms: `SlidingWindow` (default), `FixedWindow`, `TokenBucket`, `Concurrency`; partitions: `Ip`, `User`, `Tenant`
  (user and tenant fall back to the IP).
- Rejections answer `429` with `Retry-After` and a problem-details body (`code: TooManyRequests`), translated when
  error translation is on. A `GlobalPolicy` naming no policy fails when the host starts.
- Policies bind when the limiter is built, so configuration a test host adds after registration applies.

## Per-IP default

`AddPerIpSlidingWindowRateLimit(o => …)` sets a real global limiter: 600 requests per 60 seconds per client IP
(`PermitLimit`, `Window`, `SegmentsPerWindow`), skipping `ExemptPaths`. `AddApiDefaults` exempts the health and readiness
paths and takes `ApiDefaultsOptions.PerIpRateLimit` for the limits. It chains with `RateLimits:GlobalPolicy`: both must
grant. A policy with an unknown `Algorithm` or `PartitionBy` fails when the host starts.
Outside Development, `UseApiDefaults` logs one Warning when the limiter is on and both `TrustedProxies` and `TrustedNetworks` are empty: behind a reverse proxy every client then shares the proxy address.
