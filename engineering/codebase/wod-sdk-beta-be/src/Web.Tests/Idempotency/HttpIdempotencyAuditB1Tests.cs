using System.Net;
using System.Text;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Web.Idempotency;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Idempotency;

/// <summary>Audit B1 guards for <see cref="HttpIdempotencyMiddleware"/>: replayed headers, per-query and per-caller keys, replaced methods.</summary>
public sealed class HttpIdempotencyAuditB1Tests
{
    private static async Task<(WebApplication App, Func<int> Runs)> StartAsync(params (string Key, string Value)[] configuration)
    {
        var runs = 0;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["HttpIdempotency:Enabled"] = "true";
        foreach (var (key, value) in configuration)
            builder.Configuration[key] = value;
        builder.Services.AddHttpIdempotency();
        var app = builder.Build();
        app.Use((context, next) =>
        {
            if (context.Request.Headers.TryGetValue("X-Fake-Ip", out var ip))
                context.Connection.RemoteIpAddress = IPAddress.Parse(ip.ToString());
            return next(context);
        });
        app.UseHttpIdempotency();
        app.MapPost("/orders", (HttpContext context) =>
        {
            Interlocked.Increment(ref runs);
            context.Response.Headers.ETag = "\"v1\"";
            context.Response.Headers.SetCookie = "session=abc";
            return Results.Created("/orders/1", new { id = 1 });
        });
        await app.StartAsync();
        return (app, () => runs);
    }

    private static HttpRequestMessage Post(string url, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent("{\"a\":1}", Encoding.UTF8, "application/json") };
        request.Headers.Add("Idempotency-Key", "key-1");
        request.Headers.Add("X-Fake-Ip", ip);
        return request;
    }

    [Fact]
    public async Task Replay_ShouldRepeatLocationAndValidatorsButNotCookies()
    {
        var (app, runs) = await StartAsync();
        await using var _ = app;
        using var client = app.GetTestClient();

        using var first = await client.SendAsync(Post("/orders", "1.1.1.1"));
        using var replay = await client.SendAsync(Post("/orders", "1.1.1.1"));

        runs().Should().Be(1);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.Headers.Location?.OriginalString.Should().Be("/orders/1");
        replay.Headers.ETag?.Tag.Should().Be("\"v1\"");
        replay.Headers.Contains("Set-Cookie").Should().BeFalse();
        replay.Headers.Contains("Idempotent-Replayed").Should().BeTrue();
        await app.StopAsync();
    }

    [Fact]
    public async Task OtherAnonymousCallerOrQuery_ShouldRunTheHandlerAgain()
    {
        var (app, runs) = await StartAsync();
        await using var _ = app;
        using var client = app.GetTestClient();

        using var one = await client.SendAsync(Post("/orders", "1.1.1.1"));
        using var otherClient = await client.SendAsync(Post("/orders", "2.2.2.2"));
        using var otherQuery = await client.SendAsync(Post("/orders?draft=1", "1.1.1.1"));

        runs().Should().Be(3);
        await app.StopAsync();
    }

    [Fact]
    public async Task ConfiguredMethods_ShouldReplaceTheDefaults()
    {
        var (app, runs) = await StartAsync(("HttpIdempotency:Methods:0", "PUT"));
        await using var _ = app;
        using var client = app.GetTestClient();

        using var first = await client.SendAsync(Post("/orders", "1.1.1.1"));
        using var second = await client.SendAsync(Post("/orders", "1.1.1.1"));

        runs().Should().Be(2);
        await app.StopAsync();
    }
}
