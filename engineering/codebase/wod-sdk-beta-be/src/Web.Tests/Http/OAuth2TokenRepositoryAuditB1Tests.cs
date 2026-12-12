using System.Net;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Http.Auth.OAuth2ClientCredentials;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Http;

/// <summary>Audit B1 guards for the OAuth2 token repository: one failure channel and a clamped lifetime.</summary>
public sealed class OAuth2TokenRepositoryAuditB1Tests
{
    [Theory]
    [InlineData("<html>bad gateway</html>")]
    [InlineData("""{"token_type":"Bearer"}""")]
    public async Task UnusableSuccessAnswer_ShouldFailAsOneAppException_NeverARawJsonException(string payload)
    {
        var rig = new OAuth2TestRig();
        rig.TokenEndpoint.Answer = () => OAuth2TestRig.Json(HttpStatusCode.OK, payload);
        rig.AddClient("a").AddOAuth2ClientCredentials(options => OAuth2TestRig.UseCaller(options));
        await using var provider = rig.Services.BuildServiceProvider();

        var act = () => OAuth2TestRig.Client(provider, "a").GetAsync("x");

        await act.Should().ThrowAsync<AppException>().WithMessage("*has no 'access_token'*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task NonPositiveLifetime_ShouldStillCacheTheToken(int expiresIn)
    {
        var rig = new OAuth2TestRig();
        rig.TokenEndpoint.ExpiresInSeconds = expiresIn;
        rig.AddClient("a").AddOAuth2ClientCredentials(options => OAuth2TestRig.UseCaller(options));
        await using var provider = rig.Services.BuildServiceProvider();
        var client = OAuth2TestRig.Client(provider, "a");

        using var first = await client.GetAsync("x");
        using var second = await client.GetAsync("x");

        rig.TokenEndpoint.Calls.Should().Be(1);
    }
}
