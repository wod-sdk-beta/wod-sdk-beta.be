using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Meta;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Meta;

/// <summary>
/// An <c>AddApiDefaults</c> host pins its own host to HTTPS for a year and leaves the subdomains out; the host opts them in
/// through <c>HstsIncludeSubDomains</c>, which the boot floor forwards to the secure-headers preset, so one policy goes out.
/// </summary>
public sealed class ApiDefaultsHstsTests
{
    private const string HstsHeader = "Strict-Transport-Security";

    private static async Task<WebApplication> StartAsync(Action<ApiDefaultsOptions>? configure = null)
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
        var app = builder.Build();
        app.UseApiDefaults();
        app.MapGet("/", () => "ok");
        await app.StartAsync();
        return app;
    }

    /// <summary>Asks over HTTPS for a host that is not loopback: the preset sends HSTS only there, as browsers would honour it.</summary>
    private static async Task<HttpResponseMessage> GetOverHttpsAsync(WebApplication app)
    {
        using var client = app.GetTestClient();

        return await client.GetAsync(new Uri("https://api.example.test/"));
    }

    [Fact]
    public async Task AddApiDefaults_ShouldOmitIncludeSubDomains_ByDefault()
    {
        await using var app = await StartAsync();

        using var response = await GetOverHttpsAsync(app);

        response.Headers.GetValues(HstsHeader).Should().ContainSingle().Which.Should().Be("max-age=31536000");
    }

    [Fact]
    public async Task AddApiDefaults_ShouldSendIncludeSubDomains_WhenOptedIn()
    {
        await using var app = await StartAsync(options => options.HstsIncludeSubDomains = true);

        using var response = await GetOverHttpsAsync(app);

        response.Headers.GetValues(HstsHeader).Should().ContainSingle().Which.Should().Be("max-age=31536000; includeSubDomains");
    }
}
