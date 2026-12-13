using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Http.Core;
using WoD.Sdk.Beta.Be.Http.Hedging;
using WoD.Sdk.Beta.Be.Http.Resilience;
using WoD.Sdk.Beta.Be.Meta;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Meta;

/// <summary>
/// <c>AddApiDefaults</c> leaves every <see cref="HttpClient"/> as the host registered it, unless the host opts in through
/// <c>OutboundHttpDefaults</c>: the SDK resilience pipeline (retry, circuit breaker, timeouts) then wraps every client.
/// A client that adds its own resilience replaces the defaults, so its attempts never multiply.
/// </summary>
public sealed class ApiDefaultsOutboundHttpTests
{
    private const string ClientName = "stub";

    private static readonly Uri BaseAddress = new("http://stub.example.test/");

    private static readonly Uri Resource = new(BaseAddress, "resource");

    /// <summary>The attempts of one SDK retry layer: the first try plus the default retries.</summary>
    private static readonly int OneRetryLayer = 1 + new HttpResilienceOptions().MaxRetryAttempts;

    private static WebApplication Build(
        Action<ApiDefaultsOptions>? configure,
        StubHandler handler,
        Action<IServiceCollection>? register = null,
        bool registerBeforeDefaults = false)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();

        // Every client of the host, whatever its name, ends on the stub; the retry wait shrinks to zero so the always-failing cases run fast.
        builder.Services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => handler));
        builder.Services.PostConfigureAll<HttpStandardResilienceOptions>(options => options.Retry.Delay = TimeSpan.Zero);

        if (registerBeforeDefaults)
            register?.Invoke(builder.Services);

        builder.AddApiDefaults(options =>
        {
            options.EnableOtlpExporters = false;
            configure?.Invoke(options);
        });

        if (!registerBeforeDefaults)
            register?.Invoke(builder.Services);

        return builder.Build();
    }

    private static void Named(IServiceCollection services) =>
        services.AddHttpClient(ClientName, client => client.BaseAddress = BaseAddress);

    private static void On(ApiDefaultsOptions options) => options.OutboundHttpDefaults = true;

    private static HttpClient Create(WebApplication app) =>
        app.Services.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);

    [Fact]
    public async Task ApiDefaults_ShouldRetryATransientFailure_WhenOutboundDefaultsAreOn()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        await using var app = Build(On, handler, Named);
        using var client = Create(app);

        using var response = await client.GetAsync("resource");

        response.StatusCode.Should().Be(HttpStatusCode.OK, "the 503 is transient and a GET is safe to replay");
        handler.Attempts.Should().Be(2);
    }

    [Fact]
    public async Task ApiDefaults_ShouldLeaveHttpClientsAlone_ByDefault()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable, HttpStatusCode.OK);
        await using var app = Build(configure: null, handler, Named);
        using var client = Create(app);

        using var response = await client.GetAsync("resource");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "no resilience handler is on the client");
        handler.Attempts.Should().Be(1);
    }

    [Fact]
    public async Task ApiDefaults_ShouldRetryOnlyAsConfigured_WhenOutboundDefaultsAreOn()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, Named);
        using var client = Create(app);

        using var response = await client.GetAsync("resource");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "the stub never recovers");
        handler.Attempts.Should().Be(OneRetryLayer, "one retry layer: the first try plus the configured retries, nothing multiplied");
        OneRetryLayer.Should().Be(4, "the SDK default is three retries");
    }

    [Theory]
    [InlineData("typed")]
    [InlineData("default")]
    public async Task ApiDefaults_ShouldWrapTypedAndDefaultClients_WhenOutboundDefaultsAreOn(string kind)
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, services =>
        {
            if (kind == "typed")
                services.AddHttpClient<StubApi>();
        });
        using var scope = app.Services.CreateScope();
        var http = kind == "typed"
            ? scope.ServiceProvider.GetRequiredService<StubApi>().Http
            : scope.ServiceProvider.GetRequiredService<IHttpClientFactory>().CreateClient();

        using var response = await http.GetAsync(Resource);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Attempts.Should().Be(OneRetryLayer, "a typed or unnamed client gets the SDK pipeline like a named one");
    }

    [Theory]
    [InlineData("AddSdkResilience", false)]
    [InlineData("AddSdkResilience", true)]
    [InlineData("AddResilientClient named", false)]
    [InlineData("AddResilientClient named", true)]
    [InlineData("AddResilientClient typed", false)]
    [InlineData("AddResilientClient typed", true)]
    public async Task ApiDefaults_ShouldNotStackAThirdRetryLayer_WhenAClientAlreadyAddsResilience(string source, bool clientRegisteredFirst)
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, services =>
        {
            switch (source)
            {
                case "AddSdkResilience":
                    services.AddHttpClient(ClientName, client => client.BaseAddress = BaseAddress).AddSdkResilience();
                    break;
                case "AddResilientClient named":
                    services.AddResilientClient(ClientName, BaseAddress);
                    break;
                default:
                    services.AddResilientClient<StubApi>(BaseAddress);
                    break;
            }
        }, registerBeforeDefaults: clientRegisteredFirst);
        using var scope = app.Services.CreateScope();
        var http = source == "AddResilientClient typed"
            ? scope.ServiceProvider.GetRequiredService<StubApi>().Http
            : Create(app);

        using var response = await http.GetAsync(Resource);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Attempts.Should().Be(OneRetryLayer, "the client's own SDK resilience replaces the defaults instead of stacking on them");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApiDefaults_ShouldNotStackRetryOverHedging_WhenAClientAddsSdkHedging(bool clientRegisteredFirst)
    {
        const int hedgedAttempts = 2;
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, services => services
            .AddHttpClient(ClientName, client => client.BaseAddress = BaseAddress)
            .AddSdkHedging(options =>
            {
                options.MaxHedgedAttempts = hedgedAttempts;
                options.HedgingDelay = TimeSpan.FromMilliseconds(10);
            }), registerBeforeDefaults: clientRegisteredFirst);
        using var client = Create(app);

        using var response = await client.GetAsync("resource");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Attempts.Should().Be(1 + hedgedAttempts, "the hedging pipeline's own count, with no retry layer around it");
    }

    [Fact]
    public async Task ApiDefaults_ShouldApplyTheClientsOwnOptions_WhenItReplacesTheDefaults()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, services => services
            .AddHttpClient(ClientName, client => client.BaseAddress = BaseAddress)
            .AddSdkResilience(options =>
            {
                options.MaxRetryAttempts = 1;
                options.UnsafeRequestReplaySelector = request => request.Headers.Contains("Idempotency-Key");
            }));
        using var client = Create(app);
        using var request = new HttpRequestMessage(HttpMethod.Post, "resource") { Content = new StringContent("{}") };
        request.Headers.Add("Idempotency-Key", "k1");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Attempts.Should().Be(2, "the client's one retry and its replay contract win; the defaults leave no layer behind");
    }

#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is [Experimental] in Microsoft.Extensions.Http.Resilience; this test pins the recipe the docs give
    [Fact]
    public async Task ApiDefaults_ShouldGiveOneRetryLayer_WhenAClientRemovesTheDefaultsBeforeItsOwnStandardHandler()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, services => services
            .AddHttpClient(ClientName, client => client.BaseAddress = BaseAddress)
            .RemoveAllResilienceHandlers()
            .AddStandardResilienceHandler());
        using var client = Create(app);

        using var response = await client.GetAsync("resource");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Attempts.Should().Be(4, "the documented recipe: remove the defaults, then add the standard handler");
    }

#pragma warning restore EXTEXP0001

    [Fact]
    public async Task ApiDefaults_ShouldMultiplyAttempts_WhenAClientAddsAStandardHandlerWithoutRemovingTheDefaults()
    {
        var handler = new StubHandler(HttpStatusCode.ServiceUnavailable);
        await using var app = Build(On, handler, services => services
            .AddHttpClient(ClientName, client => client.BaseAddress = BaseAddress)
            .AddStandardResilienceHandler());
        using var client = Create(app);

        using var response = await client.GetAsync("resource");

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Attempts.Should().Be(16, "a direct AddStandardResilienceHandler stacks a second retry layer over the defaults: 4 x 4");
    }

    private sealed class StubApi(HttpClient http)
    {
        public HttpClient Http { get; } = http;
    }

    private sealed class StubHandler(params HttpStatusCode[] answers) : HttpMessageHandler
    {
        private int _attempts;

        public int Attempts => Volatile.Read(ref _attempts);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var attempt = Interlocked.Increment(ref _attempts);
            var status = answers[Math.Min(attempt, answers.Length) - 1];

            return Task.FromResult(new HttpResponseMessage(status) { RequestMessage = request });
        }
    }
}
