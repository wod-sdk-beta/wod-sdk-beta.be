using System.Collections.Concurrent;
using System.Diagnostics;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Trace;
using WoD.Sdk.Beta.Be.Meta;
using WoD.Sdk.Beta.Be.Observability.Tracing;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Meta;

/// <summary>
/// What an <c>AddApiDefaults</c> host traces: every request, except the probes. The ASP.NET Core activity source is process-wide,
/// so each test names its routes with its own token and reads only the requests that carry it.
/// </summary>
/// <remarks>
///   - the server stops a request's activity after the client already holds the response, so a test never reads the exporter at once
///   - a test that expects an absence sends one control request after it and waits for that request's activity; an exporter that
///     lost everything then fails the wait instead of passing the absence check
/// </remarks>
public sealed class ApiDefaultsTracingTests
{
    [Theory]
    [InlineData("health")]
    [InlineData("ready")]
    public async Task Tracing_ShouldNotRecordAHealthProbe(string probe)
    {
        var token = Guid.NewGuid().ToString("N");
        var exporter = new CollectingExporter();
        await using var app = await StartApiDefaultsAsync(exporter, token);
        using var client = app.GetTestClient();

        var traced = await TracedAfterAsync(client, exporter, token, $"/{probe}-{token}");

        traced.Should().Equal([$"GET /ping-{token}"], "a liveness or readiness probe is not worth a trace; only the control request was");
    }

    [Fact]
    public async Task Tracing_ShouldNotRecordASubPathOfTheHealthEndpoint()
    {
        var token = Guid.NewGuid().ToString("N");
        var exporter = new CollectingExporter();
        await using var app = await StartApiDefaultsAsync(exporter, token);
        using var client = app.GetTestClient();

        var traced = await TracedAfterAsync(client, exporter, token, $"/health-{token}/live");

        traced.Should().Equal([$"GET /ping-{token}"], "everything beneath an excluded path is a probe too");
    }

    [Fact]
    public async Task Tracing_ShouldRecordOtherRequests()
    {
        var token = Guid.NewGuid().ToString("N");
        var exporter = new CollectingExporter();
        await using var app = await StartApiDefaultsAsync(exporter, token);
        using var client = app.GetTestClient();

        var traced = await TracedAfterAsync(client, exporter, token);

        traced.Should().ContainSingle().Which.Should().Be($"GET /ping-{token}");
    }

    [Fact]
    public async Task ApiDefaults_ShouldNotTrace_AConfiguredProbePath()
    {
        var token = Guid.NewGuid().ToString("N");
        var exporter = new CollectingExporter();
        await using var app = await StartApiDefaultsAsync(exporter, token, options => options.TracingExcludedPaths.Add($"/api/system/status-{token}"));
        using var client = app.GetTestClient();

        var traced = await TracedAfterAsync(client, exporter, token, $"/api/system/status-{token}");

        traced.Should().Equal([$"GET /ping-{token}"], "a product's own probe path is excluded through ApiDefaultsOptions");
    }

    [Fact]
    public async Task Tracing_ShouldExcludeHealth_ByDefault()
    {
        var token = Guid.NewGuid().ToString("N");
        var exporter = new CollectingExporter();
        await using var app = await StartPlainAsync(exporter, token);
        using var client = app.GetTestClient();

        var traced = await TracedAfterAsync(client, exporter, token, $"/health/ping-{token}");

        new TracingOptions().ExcludedPaths.Should().Equal(["/health"]);
        traced.Should().Equal([$"GET /ping-{token}"], "AddOpenTelemetryTracing leaves /health and everything beneath it untraced without any option");
    }

    /// <summary>Calls each probe path, then the control request, and returns the requests of this test the exporter holds once the control's activity arrived.</summary>
    private static async Task<IReadOnlyCollection<string>> TracedAfterAsync(HttpClient client, CollectingExporter exporter, string token, params string[] probePaths)
    {
        foreach (var path in probePaths)
            (await client.GetAsync(path)).EnsureSuccessStatusCode();

        (await client.GetAsync($"/ping-{token}")).EnsureSuccessStatusCode();
        await exporter.WaitForAsync(token, $"GET /ping-{token}");
        return exporter.RequestsOf(token);
    }

    private static async Task<WebApplication> StartApiDefaultsAsync(CollectingExporter exporter, string token, Action<ApiDefaultsOptions>? configure = null)
    {
        var builder = NewBuilder(exporter);
        builder.AddApiDefaults(options =>
        {
            options.EnableHttpsRedirection = false;
            options.EnableOtlpExporters = false;
            options.ExposeOpenApi = false;
            options.EnableRateLimiting = false;
            options.HealthEndpointPath = $"/health-{token}";
            options.ReadinessEndpointPath = $"/ready-{token}";
            configure?.Invoke(options);
        });
        var app = builder.Build();
        app.UseApiDefaults();
        return await MapAndStartAsync(app, token);
    }

    private static async Task<WebApplication> StartPlainAsync(CollectingExporter exporter, string token)
    {
        var builder = NewBuilder(exporter);
        builder.Services.AddOpenTelemetryTracing("tracing-default-tests");
        var app = builder.Build();
        return await MapAndStartAsync(app, token);
    }

    private static WebApplicationBuilder NewBuilder(CollectingExporter exporter)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.ConfigureOpenTelemetryTracerProvider(tracing => tracing.AddProcessor(new SimpleActivityExportProcessor(exporter)));
        return builder;
    }

    private static async Task<WebApplication> MapAndStartAsync(WebApplication app, string token)
    {
        app.MapGet($"/ping-{token}", () => Results.Ok());
        app.MapGet($"/health-{token}/live", () => Results.Ok());
        app.MapGet($"/health/ping-{token}", () => Results.Ok());
        app.MapGet($"/api/system/status-{token}", () => Results.Ok());
        await app.StartAsync();
        return app;
    }

    /// <summary>Keeps the name of every ASP.NET Core request activity that reached the exporter.</summary>
    private sealed class CollectingExporter : BaseExporter<Activity>
    {
        private static readonly TimeSpan Bound = TimeSpan.FromSeconds(10);

        private readonly ConcurrentQueue<string> _requests = new();

        public IReadOnlyCollection<string> RequestsOf(string token) => [.. _requests.Where(name => name.Contains(token, StringComparison.Ordinal))];

        /// <summary>Polls, bounded, until the request's activity has stopped and reached the exporter.</summary>
        public async Task WaitForAsync(string token, string request)
        {
            using var timeout = new CancellationTokenSource(Bound);
            while (!RequestsOf(token).Contains(request))
            {
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(5), timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    throw new TimeoutException($"'{request}' did not reach the exporter within {Bound.TotalSeconds:0} s; it holds [{string.Join(", ", RequestsOf(token))}].");
                }
            }
        }

        public override ExportResult Export(in Batch<Activity> batch)
        {
            foreach (var activity in batch)
            {
                if (activity.Source.Name == "Microsoft.AspNetCore")
                    _requests.Enqueue(activity.DisplayName);
            }

            return ExportResult.Success;
        }
    }
}
