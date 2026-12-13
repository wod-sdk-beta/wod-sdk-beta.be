using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using WoD.Sdk.Beta.Be.Tenancy.Core;

namespace WoD.Sdk.Beta.Be.Web.Tests.Tenancy;

/// <summary>Verifies authoritative resolution precedence, tenant refusals and ambient lifetime.</summary>
public sealed class TenantResolutionTests
{
    [Fact]
    public async Task Middleware_ShouldPublishTheClaimTenant_AndClearAmbientStateAfterFailure()
    {
        var options = new TenancyConventionOptions
        {
            UseClaim = true,
        };
        var resolver = new TenantIdService(options);
        var ambient = new AmbientTenantContext();
        var tenantStore = new InMemoryTenantRepository(
        [
            new TenantInfo { Id = "claim-tenant", Name = "Claim tenant" },
        ]);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(options.ClaimType, "claim-tenant")],
                "test")),
        };
        var middleware = new TenantResolutionMiddleware(_ =>
        {
            ambient.TenantId.Should().Be("claim-tenant");
            throw new InvalidOperationException("probe");
        });

        var action = () => middleware.InvokeAsync(httpContext, resolver, ambient, tenantStore);

        await action.Should().ThrowAsync<InvalidOperationException>().WithMessage("probe");
        ambient.HasTenant.Should().BeFalse();
    }

    [Fact]
    public void Defaults_ShouldUseAuthenticatedClaimOnly()
    {
        var options = new TenancyConventionOptions();

        options.UseClaim.Should().BeTrue();
        options.UseHeader.Should().BeFalse();
        options.UseRoute.Should().BeFalse();
        options.UseSubdomain.Should().BeFalse();
    }

    [Fact]
    public async Task Resolution_ShouldAnswer403_WhenTheHeaderTenantDisagreesWithTheClaim()
    {
        var outcome = await RunAsync(claim: "tenant-a", header: "tenant-b", known: ["tenant-a", "tenant-b"]);

        outcome.Status.Should().Be(StatusCodes.Status403Forbidden);
        outcome.Body.Should().Contain("tenant_mismatch");
        outcome.ContentType.Should().StartWith("application/problem+json");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Fact]
    public async Task Resolution_ShouldAnswer404_WhenTheTenantIsUnknown()
    {
        var outcome = await RunAsync(claim: "ghost", header: null, known: ["tenant-a"]);

        outcome.Status.Should().Be(StatusCodes.Status404NotFound);
        outcome.Body.Should().Contain("tenant_unknown");
        outcome.ContentType.Should().StartWith("application/problem+json");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Fact]
    public async Task Resolution_ShouldUseTheHeader_WhenNoClaimIsPresent()
    {
        var outcome = await RunAsync(claim: null, header: "tenant-b", known: ["tenant-a", "tenant-b"]);

        outcome.Status.Should().Be(StatusCodes.Status200OK);
        outcome.NextCalled.Should().BeTrue();
        outcome.SeenTenant.Should().Be("tenant-b");
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Fact]
    public async Task Resolution_ShouldAnswer403_WhenTheHeaderDiffersFromTheClaimOnlyByCase()
    {
        var outcome = await RunAsync(claim: "tenant-a", header: "TENANT-A", known: ["tenant-a"]);

        outcome.Status.Should().Be(StatusCodes.Status403Forbidden);
        outcome.Body.Should().Contain("tenant_mismatch");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Fact]
    public async Task Resolution_ShouldAnswer403_WhenTheRouteTenantDisagreesWithTheClaim()
    {
        var outcome = await RunAsync(claim: "tenant-a", route: "tenant-b", known: ["tenant-a", "tenant-b"]);

        outcome.Status.Should().Be(StatusCodes.Status403Forbidden);
        outcome.Body.Should().Contain("tenant_mismatch");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Fact]
    public async Task Resolution_ShouldAnswer403_WhenTheSubdomainTenantDisagreesWithTheClaim()
    {
        var outcome = await RunAsync(claim: "tenant-a", subdomain: "tenant-b", known: ["tenant-a", "tenant-b"]);

        outcome.Status.Should().Be(StatusCodes.Status403Forbidden);
        outcome.Body.Should().Contain("tenant_mismatch");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Theory]
    [InlineData(TenantSource.Claim)]
    [InlineData(TenantSource.Header)]
    [InlineData(TenantSource.Route)]
    [InlineData(TenantSource.Subdomain)]
    public async Task Resolution_ShouldAnswer404_WhenTheTenantFromAnySourceIsUnknown(TenantSource source)
    {
        var outcome = await RunAsync(
            claim: source == TenantSource.Claim ? "ghost" : null,
            header: source == TenantSource.Header ? "ghost" : null,
            route: source == TenantSource.Route ? "ghost" : null,
            subdomain: source == TenantSource.Subdomain ? "ghost" : null,
            known: ["tenant-a"]);

        outcome.Status.Should().Be(StatusCodes.Status404NotFound);
        outcome.Body.Should().Contain("tenant_unknown");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    [Theory]
    [InlineData("ghost", "tenant-a")]
    [InlineData("tenant-b", "tenant-a")]
    public async Task TenancyRefusal_ShouldCarryTheBareTraceId(string claim, string known)
    {
        var activity = new Activity("tenancy-refusal");
        activity.SetIdFormat(ActivityIdFormat.W3C);
        using var started = activity.Start();

        var outcome = await RunAsync(claim: claim, header: claim == "ghost" ? null : "tenant-a", known: [known]);

        using var problem = JsonDocument.Parse(outcome.Body);
        var traceId = problem.RootElement.GetProperty("traceId").GetString();
        traceId.Should().MatchRegex("^[0-9a-f]{32}$", "a refusal carries the bare trace id the logs render, like every other problem");
        traceId.Should().Be(activity.TraceId.ToHexString());
    }

    [Fact]
    public async Task Resolution_ShouldAnswer404_WhenKnownTenantsIsEmpty()
    {
        var outcome = await RunAsync(claim: "tenant-a", known: []);

        outcome.Status.Should().Be(StatusCodes.Status404NotFound);
        outcome.Body.Should().Contain("tenant_unknown");
        outcome.NextCalled.Should().BeFalse();
    }

    [Fact]
    public async Task Resolution_ShouldAnswer404_WhenTheTenantDiffersFromAKnownTenantOnlyByCase()
    {
        var outcome = await RunAsync(claim: "TENANT-A", known: ["tenant-a"]);

        outcome.Status.Should().Be(StatusCodes.Status404NotFound);
        outcome.Body.Should().Contain("tenant_unknown");
        outcome.NextCalled.Should().BeFalse();
        outcome.AmbientCleared.Should().BeTrue();
    }

    private static async Task<Outcome> RunAsync(
        string[] known, string? claim = null, string? header = null, string? route = null, string? subdomain = null)
    {
        var options = new TenancyConventionOptions { UseClaim = true, UseHeader = true, UseRoute = true, UseSubdomain = true };
        var ambient = new AmbientTenantContext();
        var store = new InMemoryTenantRepository(known.Select(id => new TenantInfo { Id = id }));
        var body = new MemoryStream();
        var httpContext = new DefaultHttpContext();
        httpContext.Response.Body = body;
        if (claim is not null)
        {
            httpContext.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(options.ClaimType, claim)], "test"));
        }

        if (header is not null)
        {
            httpContext.Request.Headers[options.HeaderName] = header;
        }

        if (route is not null)
        {
            httpContext.Request.RouteValues[options.RouteValueKey] = route;
        }

        if (subdomain is not null)
        {
            httpContext.Request.Host = new HostString($"{subdomain}.example.com");
        }

        var nextCalled = false;
        string? seen = null;
        var middleware = new TenantResolutionMiddleware(_ =>
        {
            nextCalled = true;
            seen = ambient.TenantId;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(httpContext, new TenantIdService(options), ambient, store);

        body.Position = 0;
        return new Outcome(
            httpContext.Response.StatusCode,
            await new StreamReader(body).ReadToEndAsync(),
            httpContext.Response.ContentType ?? string.Empty,
            nextCalled,
            seen,
            !ambient.HasTenant);
    }

    private sealed record Outcome(int Status, string Body, string ContentType, bool NextCalled, string? SeenTenant, bool AmbientCleared);
}
