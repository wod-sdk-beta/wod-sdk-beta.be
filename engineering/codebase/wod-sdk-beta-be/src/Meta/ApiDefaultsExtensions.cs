using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Configuration;
using WoD.Sdk.Beta.Be.Foundation.Time;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Observability.HealthChecks;
using WoD.Sdk.Beta.Be.Observability.Logging;
using WoD.Sdk.Beta.Be.Observability.Metrics;
using WoD.Sdk.Beta.Be.Observability.Otlp;
using WoD.Sdk.Beta.Be.Observability.Tracing;
using WoD.Sdk.Beta.Be.Web.Compression;
using WoD.Sdk.Beta.Be.Web.Cors;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling;
using WoD.Sdk.Beta.Be.Web.Hosting;
using WoD.Sdk.Beta.Be.Web.OpenApi;
using WoD.Sdk.Beta.Be.Web.OutputCache;
using WoD.Sdk.Beta.Be.Http.Errors;
using WoD.Sdk.Beta.Be.Http.Resilience;
using WoD.Sdk.Beta.Be.Web.ConditionalRequests;
using WoD.Sdk.Beta.Be.Web.Idempotency;
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
using WoD.Sdk.Beta.Be.Web.RateLimit;
using WoD.Sdk.Beta.Be.Web.SecureHeaders;

namespace WoD.Sdk.Beta.Be.Meta;

/// <summary>Provides the one-import P1 boot floor (logging, tracing, metrics, health, proxy-aware hosting, OpenAPI, problem details, rate limit, output cache, compression); auth, mediator, and data stay explicit.</summary>
public static class ApiDefaultsExtensions
{
    /// <summary>Registers the SDK service baseline; pair with <see cref="UseApiDefaults"/> after <c>Build()</c>. Reads the
    /// settings files first (<see cref="SettingsFileExtensions.AddSettingsFiles{TBuilder}"/>), so <paramref name="configure"/>
    /// sees a target's and a local run's values.</summary>
    /// <param name="builder">The web application builder.</param>
    /// <param name="configure">Optional flags / service name / validator assemblies / CORS origins.</param>
    public static WebApplicationBuilder AddApiDefaults(
        this WebApplicationBuilder builder,
        Action<ApiDefaultsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddSettingsFiles();

        var options = new ApiDefaultsOptions();
        configure?.Invoke(options);
        builder.Services.AddSingleton(options);

        builder.Host.UseSerilogConventional();

        var serviceName = options.ServiceName ?? builder.Environment.ApplicationName;
        builder.Services
            .AddTimeProviders()
            .AddOpenTelemetryTracing(serviceName, tracing =>
            {
                // Probes answer every few seconds; tracing each one buries the traces that matter.
                tracing.ExcludedPaths.Clear();
                tracing.ExcludedPaths.Add(options.HealthEndpointPath);
                if (options.ReadinessEndpointPath is { } readiness)
                    tracing.ExcludedPaths.Add(readiness);
                foreach (var path in options.TracingExcludedPaths)
                    tracing.ExcludedPaths.Add(path);
            })
            .AddOpenTelemetryMetrics(serviceName);
        if (options.EnableOtlpExporters)
        {
            builder.Services.AddOtlpExporters();
        }

        builder.Services.AddHealthChecks();

        builder.Services.ConfigureValidation(options.Validation);

        if (options.ValidatorAssemblies.Count > 0)
        {
            builder.Services.AddFluentValidatorsFromAssemblies([.. options.ValidatorAssemblies]);
        }

        builder.Services
            .AddProxyAwareHosting(hosting =>
            {
                foreach (var host in options.AllowedHosts)
                    hosting.AllowedHosts.Add(host);
                foreach (var proxy in options.TrustedProxies)
                    hosting.TrustedProxies.Add(proxy);
                foreach (var network in options.TrustedNetworks)
                    hosting.TrustedNetworks.Add(network);
            })
            .AddOpenApiDefaults()
            .AddHttpProblemDetails()
            .AddHttpExceptionMapping()
            .AddConditionalRequests()
            .AddHttpIdempotency();

        if (options.EnableRateLimiting)
        {
            builder.Services.AddPerIpSlidingWindowRateLimit(limit =>
            {
                // Probes must stay reachable under load: an orchestrator that is rate limited restarts a healthy host.
                limit.ExemptPaths.Add(options.HealthEndpointPath);
                if (options.ReadinessEndpointPath is { } readiness)
                    limit.ExemptPaths.Add(readiness);
                options.PerIpRateLimit?.Invoke(limit);
            });
        }

        // Policies declared under RateLimits are added whether or not the per-IP default is on.
        builder.Services.AddConfiguredRateLimits(builder.Configuration);

        if (options.EnableOutputCache)
        {
            builder.Services.AddDefaultOutputCache();
        }

        if (options.EnableResponseCompression)
        {
            builder.Services.AddBrotliGzipCompression();
        }

        if (options.CorsOrigins.Count > 0)
        {
            builder.Services.AddDefaultCorsPolicy([.. options.CorsOrigins]);
        }

        // Opt-in: it wraps every client of the host, so a host that builds its own pipeline must not get a second one by surprise.
        if (options.OutboundHttpDefaults)
        {
            builder.Services.ConfigureHttpClientDefaults(client => client.AddSdkResilience());
        }

        return builder;
    }

    /// <summary>Adds the matching middleware pipeline and maps the OpenAPI and health endpoints.</summary>
    /// <param name="app">The built application.</param>
    /// <param name="useIdentity">Optional extras (tenancy, BFF) placed after routing and CORS and before rate limiting and output caching; registered authentication and authorization middleware follows it unless it added them.</param>
    public static WebApplication UseApiDefaults(
        this WebApplication app,
        Action<IApplicationBuilder>? useIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        var options = app.Services.GetService<ApiDefaultsOptions>() ?? new ApiDefaultsOptions();

        // Outermost: the one error pipeline - exceptions, bad requests and empty error statuses answer problem details.
        app.UseHttpProblemDetails();

        app.UseProxyAwareHosting();

        if (options.EnableRateLimiting && !app.Environment.IsDevelopment()
            && options.TrustedProxies.Count == 0 && options.TrustedNetworks.Count == 0)
        {
            app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("WoD.Sdk.Beta.Be.Meta.ApiDefaults").LogWarning(
                "The global per-IP rate limit is on but TrustedProxies and TrustedNetworks are empty: behind a reverse proxy every client shares the proxy address and one limit.");
        }

        if (options.EnableHttpsRedirection)
            app.UseHttpsRedirection();

        app.UseOwaspSecureHeaders(headers =>
        {
            headers.EnableCrossOriginOpenerPolicy = options.EnableCrossOriginOpenerPolicy;
            headers.AllowOpenerPopups = options.AllowCrossOriginOpenerPopups;
            headers.HstsIncludeSubDomains = options.HstsIncludeSubDomains;
            headers.EnableCrossOriginEmbedderPolicy = options.EnableCrossOriginEmbedderPolicy;
            foreach (var path in options.CrossOriginEmbeddingPaths)
                headers.CrossOriginEmbeddingPaths.Add(path);
        });

        if (options.EnableResponseCompression)
        {
            app.UseResponseCompression();
        }

        // Inert until the ConditionalRequests section enables it; inside compression so it hashes the plain body.
        app.UseConditionalRequests();

        // The app bundle short-circuits before routing and authentication, yet still carries the headers and encoding.
        if (options.SpaHosting is { } spaHosting)
        {
            app.UseSpaHosting(spaHosting);
        }

        app.UseRouting();

        if (options.CorsOrigins.Count > 0)
        {
            // AddDefaultCorsPolicy registers a named policy; a bare UseCors() would look for an unnamed one and send no headers.
            app.UseCors(Web.Cors.CorsServiceCollectionExtensions.DefaultPolicyName);
        }

        useIdentity?.Invoke(app);

        // A host that registered authentication or authorization services gets the middleware here, after routing, unless its callback added it.
        if (!((IApplicationBuilder)app).Properties.ContainsKey("__AuthenticationMiddlewareSet") && app.Services.GetService<IAuthenticationSchemeProvider>() is not null)
            app.UseAuthentication();
        if (!((IApplicationBuilder)app).Properties.ContainsKey("__AuthorizationMiddlewareSet") && app.Services.GetService<IAuthorizationPolicyProvider>() is not null)
            app.UseAuthorization();

        app.UseRateLimiter();

        // Inert until the HttpIdempotency section enables it; after authentication so keys are scoped per caller.
        app.UseHttpIdempotency();

        if (options.EnableOutputCache)
        {
            app.UseOutputCache();
        }

        // Default-safe: expose the OpenAPI schema only on a local run unless explicitly forced — deployed dev runs as
        // Development, and a reachable schema leaks API shape there as much as in Production (API9).
        if (options.ExposeOpenApi ?? app.Environment.IsLocalRun(app.Configuration))
        {
            app.MapOpenApiEndpoint();
        }

        // Liveness must stay reachable by unauthenticated probes, even under a default-deny fallback policy. With a
        // readiness endpoint, the readiness checks leave liveness, so a host whose database is down is not restarted.
        if (options.ReadinessEndpointPath is { } readinessPath)
        {
            var tag = options.ReadinessTag;
            app.MapHealthChecks(options.HealthEndpointPath, new HealthCheckOptions { Predicate = check => !check.Tags.Contains(tag) })
                .AllowAnonymous();
            app.MapHealthChecks(readinessPath, new HealthCheckOptions { Predicate = check => check.Tags.Contains(tag) })
                .AllowAnonymous();
        }
        else
        {
            app.MapHealthChecks(options.HealthEndpointPath).AllowAnonymous();
        }

        // Fallback endpoints rank last, so the application's own endpoints still win whenever they are mapped.
        if (options.SpaHosting is { } spaFallback)
        {
            app.MapSpaFallback(spaFallback);
        }

        return app;
    }
}
