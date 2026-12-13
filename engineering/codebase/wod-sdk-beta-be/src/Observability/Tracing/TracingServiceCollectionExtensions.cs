using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace WoD.Sdk.Beta.Be.Observability.Tracing;

/// <summary>Provides OpenTelemetry tracer registration with conventional auto-instrumentation.</summary>
public static class TracingServiceCollectionExtensions
{
    /// <summary>Adds OpenTelemetry tracing auto-instrumented for ASP.NET Core, HttpClient, gRPC, SqlClient, EF Core, and Redis; no exporters (pair with <c>Observability.Otlp</c>, <c>.Prometheus</c>, etc.).</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="serviceName">Logical service name for the resource.</param>
    /// <param name="configure">Optional tracing options, such as the request paths left untraced.</param>
    public static IServiceCollection AddOpenTelemetryTracing(this IServiceCollection services, string serviceName, Action<TracingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);

        var options = new TracingOptions();
        configure?.Invoke(options);
        var excluded = options.ExcludedPaths.Select(path => new PathString(path)).ToArray();

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName))
            .WithTracing(tracing =>
            {
                // Collect every brand-prefixed ActivitySource (WoD.Messaging, …) — wildcard match.
                tracing.AddSource("WoD.*");
                tracing.AddAspNetCoreInstrumentation(instrumentation => instrumentation.Filter = context => !IsExcluded(context.Request.Path, excluded));
                tracing.AddHttpClientInstrumentation();
                tracing.AddGrpcClientInstrumentation();
                tracing.AddSqlClientInstrumentation();
                tracing.AddEntityFrameworkCoreInstrumentation();
                tracing.AddRedisInstrumentation();
            });

        return services;
    }

    private static bool IsExcluded(PathString path, PathString[] excluded)
    {
        foreach (var prefix in excluded)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
