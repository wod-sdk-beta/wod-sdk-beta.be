using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Meta;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Meta;

/// <summary>The output cache an <c>AddApiDefaults</c> host serves without any opt-in.</summary>
public sealed class ApiDefaultsOutputCacheTests
{
    [Fact]
    public async Task ApiDefaults_ShouldServeOutputCache_ByDefault()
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
        await using var app = builder.Build();
        app.UseApiDefaults();
        var executions = 0;
        app.MapGet("/cached", () => $"run {Interlocked.Increment(ref executions)}")
            .CacheOutput(WoD.Sdk.Beta.Be.Web.OutputCache.OutputCacheServiceCollectionExtensions.DefaultPolicyName);
        await app.StartAsync();
        using var client = app.GetTestClient();

        (await client.GetStringAsync("/cached")).Should().Be("run 1");
        (await client.GetStringAsync("/cached")).Should().Be("run 1", "the default 60-second policy served the second call from the cache");
        executions.Should().Be(1);
    }
}
