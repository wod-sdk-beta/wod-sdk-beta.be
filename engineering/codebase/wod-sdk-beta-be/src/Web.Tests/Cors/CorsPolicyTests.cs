using AwesomeAssertions;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Web.Cors;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Cors;

/// <summary>Covers the default CORS preset: it names its origins, and an empty list is refused rather than read as any origin.</summary>
public sealed class CorsPolicyTests
{
    [Fact]
    public void AddDefaultCorsPolicy_ShouldThrow_WhenNoOriginIsGiven()
    {
        var add = () => new ServiceCollection().AddDefaultCorsPolicy();

        add.Should().Throw<ArgumentException>().WithParameterName("allowedOrigins");
    }

    [Fact]
    public void AddDefaultCorsPolicy_ShouldAllowOnlyTheGivenOrigins()
    {
        using var provider = new ServiceCollection()
            .AddDefaultCorsPolicy("https://app.example.com", "https://admin.example.com")
            .BuildServiceProvider();

        var policy = provider.GetRequiredService<IOptions<CorsOptions>>().Value.GetPolicy(WoD.Sdk.Beta.Be.Web.Cors.CorsServiceCollectionExtensions.DefaultPolicyName);

        policy.Should().NotBeNull();
        policy!.AllowAnyOrigin.Should().BeFalse();
        policy.Origins.Should().BeEquivalentTo("https://app.example.com", "https://admin.example.com");
        policy.SupportsCredentials.Should().BeFalse();
    }
}
