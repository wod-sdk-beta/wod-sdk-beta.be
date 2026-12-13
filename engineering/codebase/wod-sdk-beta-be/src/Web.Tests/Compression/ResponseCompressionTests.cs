using System.Net.Http.Headers;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Web.Compression;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Compression;

/// <summary>
/// Covers <c>AddBrotliGzipCompression</c> over an in-memory TestServer host: a cacheable JSON body is compressed, and a
/// response that says <c>Cache-Control: no-store</c> (a token) or an endpoint marked <c>WithoutResponseCompression</c>
/// goes out as written, since compressing a secret under attacker-influenced input leaks it (BREACH).
/// </summary>
public sealed class ResponseCompressionTests
{
    private static readonly string[] Payload = [.. Enumerable.Range(0, 60).Select(i => $"item-{i:D3}-compressible-compressible")];

    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddBrotliGzipCompression();
        var app = builder.Build();
        app.UseResponseCompression();
        // A mark set ahead of the endpoint is the supported late path: it lands before the first write decides the encoding.
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/middleware-token"))
                context.Response.Headers.CacheControl = "no-store";
            await next(context);
        });
        app.MapGet("/middleware-token", () => Results.Json(Payload));
        app.MapGet("/cacheable", (HttpContext context) => Json(context, "public, max-age=60"));
        app.MapGet("/plain", () => Results.Json(Payload));
        app.MapGet("/no-cache", (HttpContext context) => Json(context, "no-cache"));
        app.MapGet("/token", (HttpContext context) => Json(context, "no-store"));
        app.MapGet("/token-multi", (HttpContext context) => Json(context, "private, No-Store, max-age=0"));
        app.MapGet("/opted-out", () => Results.Json(Payload)).WithoutResponseCompression();
        app.MapGroup("/opted-out-group").WithoutResponseCompression().MapGet("/data", () => Results.Json(Payload));
        await app.StartAsync();
        return app;
    }

    private static IResult Json(HttpContext context, string cacheControl)
    {
        context.Response.Headers.CacheControl = cacheControl;
        return Results.Json(Payload);
    }

    private static async Task<HttpResponseMessage> GetAsync(WebApplication app, string path)
    {
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        return await client.SendAsync(request);
    }

    [Theory]
    [InlineData("/plain")]
    [InlineData("/cacheable")]
    [InlineData("/no-cache")]
    public async Task Compression_ShouldStillCompressCacheableJson(string path)
    {
        await using var app = await StartAsync();

        using var response = await GetAsync(app, path);

        response.Content.Headers.ContentEncoding.Should().ContainSingle().Which.Should().Be("br");
    }

    [Theory]
    [InlineData("/token")]
    [InlineData("/token-multi")]
    public async Task Compression_ShouldSkipANoStoreResponse(string path)
    {
        await using var app = await StartAsync();

        using var response = await GetAsync(app, path);

        response.Content.Headers.ContentEncoding.Should().BeEmpty();
        (await response.Content.ReadAsStringAsync()).Should().Contain("item-000-compressible");
    }

    [Fact]
    public async Task Compression_ShouldSkip_WhenNoStoreIsSetByMiddlewareBeforeNext()
    {
        await using var app = await StartAsync();

        using var response = await GetAsync(app, "/middleware-token");

        response.Content.Headers.ContentEncoding.Should().BeEmpty();
        (await response.Content.ReadAsStringAsync()).Should().Contain("item-000-compressible");
    }

    [Theory]
    [InlineData("/opted-out")]
    [InlineData("/opted-out-group/data")]
    public async Task Compression_ShouldSkipAnEndpointMarkedWithoutResponseCompression(string path)
    {
        await using var app = await StartAsync();

        using var response = await GetAsync(app, path);

        response.Content.Headers.ContentEncoding.Should().BeEmpty();
        (await response.Content.ReadAsStringAsync()).Should().Contain("item-000-compressible");
    }
}
