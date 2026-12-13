# WoD.Sdk.Beta.Be.Http

> Outbound HTTP — plain typed and named clients, wrapped in the standard Polly v8 resilience pipeline.

Namespaces:
- `WoD.Sdk.Beta.Be.Http.Resilience` — the resilience handler + options
- `WoD.Sdk.Beta.Be.Http.Core` — plain typed / named clients

## Typed / named client

```csharp
// typed client class
builder.Services.AddResilientClient<WeatherClient>(new Uri("https://weather.example.com"));

// named client (resolve via IHttpClientFactory)
builder.Services.AddResilientClient("github", new Uri("https://api.github.com"));
```

Both wire the **base address** and the **standard resilience** pipeline: replay-safe retry, circuit breaker and
per-attempt timeout, inside a total-request timeout.

GET, HEAD, OPTIONS and TRACE may retry. POST, PATCH, PUT, DELETE, CONNECT and
custom methods run once unless `UnsafeRequestReplaySelector` confirms an
operation-level idempotency contract. `StreamContent` is never replayed.

Tune resilience or the client inline:

```csharp
builder.Services.AddResilientClient("billing", new Uri("https://billing.internal"),
    configureResilience: r =>
    {
        r.MaxRetryAttempts = 5;
        r.TotalRequestTimeout = TimeSpan.FromSeconds(60);
        r.UnsafeRequestReplaySelector = request => request.Headers.Contains("Idempotency-Key");
    },
    configureClient: c => c.DefaultRequestHeaders.Add("X-Tenant", "acme"));
```

## Resilience on every client (opt-in)

A host that registers many `HttpClient`s puts the same pipeline on all of them in one line, through
`ConfigureHttpClientDefaults`:

```csharp
builder.AddApiDefaults(o => o.OutboundHttpDefaults = true);
```

Default off: `AddApiDefaults` leaves every client as the host registered it. When on, a client's own SDK resilience
replaces the defaults instead of stacking on them: `AddSdkResilience`, `AddSdkHedging` and `AddResilientClient` each drop
every resilience handler already on the client before they add theirs, so a plain client makes 1 + `MaxRetryAttempts`
attempts (4 by default) and a client with its own SDK helper makes the same count it would make with the option off.

- The SDK helpers are not meant to be chained on one client: the last one wins.
- A client that adds Microsoft's `AddStandardResilienceHandler` directly must call `RemoveAllResilienceHandlers()` first.
  Without it the client carries two retry layers and the attempts multiply (4 x 4 = 16 against a server that always
  answers 503). `RemoveAllResilienceHandlers` is `[Experimental]` (diagnostic `EXTEXP0001`) in
  `Microsoft.Extensions.Http.Resilience` 10.8.0, so the call site suppresses it:

```csharp
#pragma warning disable EXTEXP0001 // [Experimental] in Microsoft.Extensions.Http.Resilience
services.AddHttpClient("billing").RemoveAllResilienceHandlers().AddStandardResilienceHandler();
#pragma warning restore EXTEXP0001
```

## Refit

The SDK ships no Refit wrapper. A host that wants Refit registers it with Refit's own `AddRefitClient<TApi>()` and
adds the pipeline on the returned builder: `.AddSdkResilience()`.

## Resilience defaults

`HttpResilienceOptions` — overridable per client:

| Option | Default | Meaning |
|---|---|---|
| `MaxRetryAttempts` | 3 | retries after the first try |
| `RetryDelay` | 2s | base delay between retries |
| `AttemptTimeout` | 10s | per-attempt timeout |
| `TotalRequestTimeout` | 30s | budget for the whole logical request incl. retries |
| `CircuitBreakerSamplingDuration` | 30s | failure-rate window (≥ 2× attempt timeout) |
| `CircuitBreakerFailureRatio` | 0.1 | trip threshold (10%) |
| `UnsafeRequestReplaySelector` | null | explicit replay contract for unsafe methods |

`AddSdkHedging` is an alternative client pipeline for latency-sensitive calls.
It applies the same replay selector and rejects `StreamContent`; register a
separate `AddSdkResilience` client for streaming operations. Discarded retry
responses and losing hedged responses are disposed by the resilience pipeline.

Backed by `Microsoft.Extensions.Http.Resilience` (Polly v8). OTel HttpClient instrumentation is wired by the observability package, so these calls are traced automatically.

## See also

- `…Observability.Tracing` — outbound spans for every call
- `…Auth` — outbound credentials: OAuth2 tokens and mutual TLS
- [Microsoft.Extensions.Http.Resilience](https://learn.microsoft.com/dotnet/core/resilience/http-resilience)
