# WoD.Sdk.Beta.Be.Observability.Tracing

> OpenTelemetry tracer wiring with conventional auto-instrumentation. Exporters live in sibling packages.

## Install

```
dotnet add package WoD.Sdk.Beta.Be.Observability.Tracing
# Pair with one or more exporters:
dotnet add package WoD.Sdk.Beta.Be.Observability.Otlp
dotnet add package WoD.Sdk.Beta.Be.Observability.AzureMonitor
```

## Usage

```csharp
builder.Services.AddOpenTelemetryTracing("my-service");
builder.Services.AddOtlpExporters(new Uri("https://collector:4317"));
```

Auto-instrumented sources: ASP.NET Core · HttpClient · gRPC client · SqlClient · EF Core · StackExchange.Redis.

## Health probes stay untraced

`TracingOptions.ExcludedPaths` (default `["/health"]`) keeps those request paths, and everything beneath them (`/health/live`), out of the ASP.NET Core instrumentation; the match is by path segment and ignores case, so `/healthy` is still traced:

```csharp
builder.Services.AddOpenTelemetryTracing("my-service", tracing => tracing.ExcludedPaths.Add("/ready"));
```

`AddApiDefaults` replaces the list with its `HealthEndpointPath` and `ReadinessEndpointPath`, which are always excluded. A probe of the product's own, such as a status route, goes on `ApiDefaultsOptions.TracingExcludedPaths` (default empty, added on top of those two):

```csharp
builder.AddApiDefaults(options => options.TracingExcludedPaths.Add("/api/system/status"));
```

## See also

- [OpenTelemetry .NET](https://opentelemetry.io/docs/instrumentation/net/)
