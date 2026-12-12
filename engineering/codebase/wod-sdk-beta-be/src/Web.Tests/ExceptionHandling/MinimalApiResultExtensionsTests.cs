using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Mediator.Result;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Extensions;
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.ExceptionHandling;

/// <summary>Audit B1: a minimal-API endpoint renders an <c>AppError</c> or a result carrier as the SDK problem details.</summary>
public sealed class MinimalApiResultExtensionsTests
{
    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddHttpProblemDetails();
        var app = builder.Build();
        app.UseHttpProblemDetails();
        app.MapGet("/error", () => AppErrorFactory.NotFound("missing").ToProblemResult());
        app.MapGet("/ok", () => Result<int>.Ok(5).ToHttpResult(value => Results.Ok(value)));
        app.MapGet("/conflict", () => Result<int>.Fail(AppErrorFactory.Conflict("taken")).ToHttpResult(value => Results.Ok(value)));
        app.MapGet("/app", () => AppResult<int>.Fail(AppErrorFactory.Conflict("taken")).ToHttpResult(value => Results.Ok(value)));
        app.MapGet("/plain", () => Result.Ok().ToHttpResult(() => Results.NoContent()));
        await app.StartAsync();
        return app;
    }

    [Theory]
    [InlineData("/error", HttpStatusCode.NotFound)]
    [InlineData("/conflict", HttpStatusCode.Conflict)]
    [InlineData("/app", HttpStatusCode.Conflict)]
    [InlineData("/ok", HttpStatusCode.OK)]
    [InlineData("/plain", HttpStatusCode.NoContent)]
    public async Task Endpoint_ShouldRenderTheMappedStatus(string path, HttpStatusCode expected)
    {
        await using var app = await StartAsync();
        using var client = app.GetTestClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(expected);
        if ((int)expected >= 400)
        {
            response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
            (await response.Content.ReadAsStringAsync()).Should().Contain("traceId");
        }

        await app.StopAsync();
    }
}
