using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using AwesomeAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Meta;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Meta;

/// <summary>Audit B1 guards for <c>AddApiDefaults</c>/<c>UseApiDefaults</c>: a real per-IP limit with open probes, one error pipeline, and auth middleware at the seam.</summary>
public sealed class ApiDefaultsAuditB1Tests
{
    private sealed record Payload(string Name);

    private sealed class HeaderAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
            Task.FromResult(Request.Headers.ContainsKey("X-Test-Subject")
                ? AuthenticateResult.Success(new AuthenticationTicket(
                    new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "u1")], "test")), "test"))
                : AuthenticateResult.NoResult());
    }

    private static async Task<WebApplication> StartAsync(Action<ApiDefaultsOptions>? configure = null, bool authentication = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddApiDefaults(options =>
        {
            options.EnableHttpsRedirection = false;
            options.EnableOtlpExporters = false;
            options.ExposeOpenApi = false;
            configure?.Invoke(options);
        });
        if (authentication)
        {
            builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, HeaderAuthenticationHandler>("test", _ => { });
            builder.Services.AddAuthorization();
        }

        var app = builder.Build();
        app.UseApiDefaults();
        app.MapGet("/ping", () => "pong");
        app.MapGet("/secured", () => "secret").RequireAuthorization();
        app.MapPost("/echo", (Payload payload) => payload.Name);
        await app.StartAsync();
        return app;
    }

    [Fact]
    public async Task DefaultRateLimit_ShouldAnswer429AfterThePermitsAndKeepProbesOpen()
    {
        await using var app = await StartAsync(options =>
        {
            options.ReadinessEndpointPath = "/ready";
            options.PerIpRateLimit = limit => limit.PermitLimit = 3;
        });
        using var client = app.GetTestClient();

        for (var i = 0; i < 3; i++)
            (await client.GetAsync("/ping")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await client.GetAsync("/ping")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        (await client.GetAsync("/health")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/ready")).StatusCode.Should().Be(HttpStatusCode.OK);
        await app.StopAsync();
    }

    [Fact]
    public async Task MalformedJsonBody_ShouldAnswer400ProblemDetails()
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();
        using var body = new StringContent("{ not json", Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/echo", body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        await app.StopAsync();
    }

    [Fact]
    public async Task RegisteredAuthentication_ShouldGuardEndpointsWithoutACallback()
    {
        await using var app = await StartAsync(authentication: true);
        using var client = app.GetTestClient();
        using var signedIn = new HttpRequestMessage(HttpMethod.Get, "/secured");
        signedIn.Headers.Add("X-Test-Subject", "u1");

        (await client.GetAsync("/secured")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await client.SendAsync(signedIn)).StatusCode.Should().Be(HttpStatusCode.OK);
        await app.StopAsync();
    }

    private sealed class CaptureProvider : ILoggerProvider
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public ILogger CreateLogger(string categoryName) => new CaptureLogger(Entries);

        public void Dispose()
        {
        }

        private sealed class CaptureLogger(List<(LogLevel, string)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private static async Task<List<(LogLevel Level, string Message)>> StartLoggingAsync(string environment, Action<ApiDefaultsOptions>? configure = null)
    {
        var capture = new CaptureProvider();
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddApiDefaults(options =>
        {
            options.EnableHttpsRedirection = false;
            options.EnableOtlpExporters = false;
            options.ExposeOpenApi = false;
            configure?.Invoke(options);
        });
        // Serilog replaces the logging providers, so the capture swaps the whole factory after the defaults register.
        builder.Services.AddSingleton<ILoggerFactory>(new LoggerFactory([capture]));
        await using var app = builder.Build();
        app.UseApiDefaults();
        await app.StartAsync();
        await app.StopAsync();
        return capture.Entries;
    }

    [Fact]
    public void PerIpRateLimitOptions_ShouldDefaultTo600Per60Seconds()
    {
        var limit = new WoD.Sdk.Beta.Be.Web.RateLimit.PerIpRateLimitOptions();

        limit.PermitLimit.Should().Be(600);
        limit.Window.Should().Be(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task UnconfiguredProxyTrust_ShouldWarnOnceOutsideDevelopment()
    {
        var entries = await StartLoggingAsync("Production");

        entries.Count(e => e.Level == LogLevel.Warning && e.Message.Contains("TrustedProxies")).Should().Be(1);
    }

    [Fact]
    public async Task ProxyTrustWarning_ShouldStaySilentInDevelopmentWithTrustOrWithoutTheLimiter()
    {
        (await StartLoggingAsync("Development")).Should().NotContain(e => e.Message.Contains("TrustedProxies"));
        (await StartLoggingAsync("Production", o => o.TrustedProxies.Add("10.0.0.1"))).Should().NotContain(e => e.Message.Contains("TrustedProxies"));
        (await StartLoggingAsync("Production", o => o.TrustedNetworks.Add("10.0.0.0/8"))).Should().NotContain(e => e.Message.Contains("TrustedProxies"));
        (await StartLoggingAsync("Production", o => o.EnableRateLimiting = false)).Should().NotContain(e => e.Message.Contains("TrustedProxies"));
    }

    [Theory]
    [InlineData("Algorithm", "Bogus")]
    [InlineData("PartitionBy", "Bogus")]
    public async Task UnknownRateLimitAlgorithmOrPartition_ShouldFailAtStart(string key, string value)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["RateLimits:Policies:p:Algorithm"] = "FixedWindow",
            ["RateLimits:Policies:p:PartitionBy"] = "Ip",
            [$"RateLimits:Policies:p:{key}"] = value,
        });
        builder.AddApiDefaults(options =>
        {
            options.EnableHttpsRedirection = false;
            options.EnableOtlpExporters = false;
            options.ExposeOpenApi = false;
        });
        await using var app = builder.Build();
        app.UseApiDefaults();

        var start = async () => await app.StartAsync();

        await start.Should().ThrowAsync<OptionsValidationException>().WithMessage($"*{key}*");
    }
}
