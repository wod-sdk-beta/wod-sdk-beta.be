#pragma warning disable CS0618 // exercises the older entry points kept for existing hosts
using System.Net;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling;
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.ExceptionHandling;

/// <summary>A <see cref="BadHttpRequestException"/> that reaches the SDK's exception chain is the client's 400, 413 or 415, never the 500 fallback.</summary>
/// <remarks>
///   - each case runs with <c>RouteHandlerOptions.ThrowOnBadRequest</c> on (what Development sets) and off (the default elsewhere)
///   - off, minimal APIs answer a binding failure themselves and throw nothing; a body a route reads by hand still throws (Kestrel's 413) and reaches the chain
/// </remarks>
public sealed class BadHttpRequestMappingTests
{
    private sealed record Item(string Name);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MalformedJson_ShouldAnswerA400Problem_NeverA500(bool throwOnBadRequest)
    {
        var logs = new List<(LogLevel Level, string Category)>();
        await using var app = await StartAsync(logs, throwOnBadRequest);
        using var client = app.GetTestClient();

        using var response = await client.PostAsync("/items", new StringContent("{\"name\":", Encoding.UTF8, "application/json"));

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        problem.GetProperty("status").GetInt32().Should().Be(400);
        AssertNoServerFault(logs);
        if (!throwOnBadRequest) return; // the framework wrote this one itself; the chain never ran

        using var reference = await client.GetAsync("/throw/validation");
        var validation = await ReadProblemAsync(reference, HttpStatusCode.BadRequest);
        problem.GetProperty("type").GetString().Should().Be(validation.GetProperty("type").GetString());
        problem.GetProperty("title").GetString().Should().Be(validation.GetProperty("title").GetString());
        problem.GetProperty("detail").GetString().Should().NotContain("JSON", "the wire parser's words stay out of the response");
        AssertLoggedByTheHandler(logs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizeBody_ShouldAnswer413(bool throwOnBadRequest)
    {
        var logs = new List<(LogLevel Level, string Category)>();
        await using var app = await StartAsync(logs, throwOnBadRequest);
        using var client = app.GetTestClient();

        using var response = await client.PostAsync("/limited", new StringContent(new string('x', 64), Encoding.UTF8, "application/json"));

        var problem = await ReadProblemAsync(response, HttpStatusCode.RequestEntityTooLarge);
        problem.GetProperty("status").GetInt32().Should().Be(413);
        problem.GetProperty("code").GetString().Should().Be("PayloadTooLarge");
        AssertNoServerFault(logs);
        AssertLoggedByTheHandler(logs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnsupportedMediaType_ShouldAnswer415(bool throwOnBadRequest)
    {
        var logs = new List<(LogLevel Level, string Category)>();
        await using var app = await StartAsync(logs, throwOnBadRequest);
        using var client = app.GetTestClient();

        using var response = await client.PostAsync("/unsupported", new StringContent("name=a", Encoding.UTF8, "text/plain"));

        var problem = await ReadProblemAsync(response, HttpStatusCode.UnsupportedMediaType);
        problem.GetProperty("status").GetInt32().Should().Be(415);
        problem.GetProperty("code").GetString().Should().Be("UnsupportedMediaType");
        AssertNoServerFault(logs);
        AssertLoggedByTheHandler(logs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WrongContentTypeOnABoundBody_ShouldAnswer415FromTheFramework_WithoutThrowing(bool throwOnBadRequest)
    {
        var logs = new List<(LogLevel Level, string Category)>();
        await using var app = await StartAsync(logs, throwOnBadRequest);
        using var client = app.GetTestClient();

        using var response = await client.PostAsync("/items", new StringContent("name=a", Encoding.UTF8, "text/plain"));

        response.StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType, "the framework sets 415 itself and throws nothing, so the chain is not involved");
        AssertNoServerFault(logs);
    }

    private static void AssertNoServerFault(List<(LogLevel Level, string Category)> logs) =>
        logs.Should().NotContain(entry => entry.Level >= LogLevel.Warning && entry.Category.StartsWith("WoD", StringComparison.Ordinal), "a client's bad request is not a server fault");

    private static void AssertLoggedByTheHandler(List<(LogLevel Level, string Category)> logs) =>
        logs.Should().Contain(entry => entry.Level == LogLevel.Information && entry.Category.Contains("BadHttpRequest", StringComparison.Ordinal));

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        response.StatusCode.Should().Be(expected);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static async Task<WebApplication> StartAsync(List<(LogLevel Level, string Category)> logs, bool throwOnBadRequest)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Logging.SetMinimumLevel(LogLevel.Trace);
        builder.Logging.AddProvider(new CaptureProvider(logs));
        builder.Services.AddTraceAwareProblemDetails().AddAppExceptionHandling();
        builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = throwOnBadRequest);
        var app = builder.Build();
        app.UseExceptionHandler();
        app.MapPost("/items", (Item item) => Results.Ok(item));
        app.MapPost("/limited", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            // Kestrel throws exactly this once a hand-read body passes MaxRequestBodySize; TestServer has no limit of its own.
            if (body.Length > 16) throw new BadHttpRequestException("Request body too large.", StatusCodes.Status413PayloadTooLarge);
            return Results.Ok();
        });
        app.MapPost("/unsupported", (HttpContext context) =>
        {
            // A route that reads its body by hand and refuses a content type it cannot read.
            if (!context.Request.HasJsonContentType()) throw new BadHttpRequestException("Unsupported content type.", StatusCodes.Status415UnsupportedMediaType);
            return Results.Ok();
        });
        app.MapGet("/throw/validation", void () => AppErrorFactory.Validation().Throw());
        await app.StartAsync();
        return app;
    }

    private sealed class CaptureProvider(List<(LogLevel Level, string Category)> logs) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Capture(logs, categoryName);

        public void Dispose()
        {
        }

        private sealed class Capture(List<(LogLevel Level, string Category)> logs, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (logs) logs.Add((logLevel, category));
            }
        }
    }
}
