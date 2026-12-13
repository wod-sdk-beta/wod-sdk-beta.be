using System.Net;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Meta;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Web.Tests.Tenancy;

/// <summary>Verifies the 403 and 404 tenant refusals through a real <c>AddApiDefaults</c> host: services, pipeline order and problem details.</summary>
public sealed class TenantHostPipelineTests
{
    private const string ClaimHeader = "X-Test-Tenant-Claim";

    [Fact]
    public async Task Host_ShouldAnswerProblemJson403_WhenTheHeaderTenantDisagreesWithTheClaim()
    {
        await using var host = await StartAsync(["tenant-a", "tenant-b"]);

        using var response = await host.GetAsync(claim: "tenant-a", header: "tenant-b");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonElement.Parse(await response.Content.ReadAsStringAsync());
        problem.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status403Forbidden);
        problem.GetProperty("detail").GetString().Should().Contain("tenant_mismatch");
        host.Handled.Should().Be(0);
    }

    [Fact]
    public async Task Host_ShouldAnswerProblemJson404_WhenTheTenantIsUnknown()
    {
        await using var host = await StartAsync(["tenant-a"]);

        using var response = await host.GetAsync(claim: "ghost");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = JsonElement.Parse(await response.Content.ReadAsStringAsync());
        problem.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status404NotFound);
        problem.GetProperty("detail").GetString().Should().Contain("tenant_unknown");
        host.Handled.Should().Be(0);
    }

    [Fact]
    public async Task Host_ShouldAnswer404_WhenKnownTenantsIsEmpty()
    {
        await using var host = await StartAsync([]);

        using var response = await host.GetAsync(claim: "tenant-a");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().Contain("tenant_unknown");
        host.Handled.Should().Be(0);
    }

    [Fact]
    public async Task Host_ShouldServeTheRequestAsTheTenant_WhenTheClaimAndHeaderAgreeAndTheTenantIsKnown()
    {
        await using var host = await StartAsync(["tenant-a"]);

        using var response = await host.GetAsync(claim: "tenant-a", header: "tenant-a");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("tenant-a");
        host.Handled.Should().Be(1);
    }

    private static async Task<TenantHost> StartAsync(string[] knownTenants)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddApiDefaults(options =>
        {
            options.EnableHttpsRedirection = false;
            options.EnableOtlpExporters = false;
            options.ExposeOpenApi = false;
            options.EnableRateLimiting = false;
        });
        builder.Services.AddTenancy(options =>
        {
            options.UseHeader = true;
            foreach (var id in knownTenants)
            {
                options.KnownTenants.Add(new TenantInfo { Id = id });
            }
        });

        var app = builder.Build();
        app.UseApiDefaults(pipeline =>
        {
            pipeline.Use((context, next) =>
            {
                if (context.Request.Headers.TryGetValue(ClaimHeader, out var claim))
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", claim.ToString())], "test"));
                }

                return next(context);
            });
            pipeline.UseTenantResolution();
        });

        var host = new TenantHost(app);
        app.MapGet("/whoami", (ITenantContext tenant) =>
        {
            host.Handled++;
            return tenant.TenantId;
        });
        await app.StartAsync();
        return host;
    }

    private sealed class TenantHost(WebApplication app) : IAsyncDisposable
    {
        private HttpClient? _client;

        public int Handled { get; set; }

        public async Task<HttpResponseMessage> GetAsync(string? claim = null, string? header = null)
        {
            _client ??= app.GetTestServer().CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
            if (claim is not null)
            {
                request.Headers.Add(ClaimHeader, claim);
            }

            if (header is not null)
            {
                request.Headers.Add("X-Tenant-Id", header);
            }

            return await _client.SendAsync(request);
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            await app.DisposeAsync();
        }
    }
}
