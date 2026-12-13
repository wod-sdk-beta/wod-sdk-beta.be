using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Web.ErrorMapping;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling;
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.ErrorMapping;

/// <summary>The <c>code</c> a framework error status gets, and the bare <c>traceId</c> a problem carries.</summary>
public sealed class ProblemCodeBackfillTests
{
    private static readonly string[] TransportCodes = ["MethodNotAllowed", "Gone", "PayloadTooLarge", "UnsupportedMediaType", "HttpError"];

    private static readonly ServiceProvider Provider = new ServiceCollection().AddLogging().AddHttpProblemDetails().BuildServiceProvider();

    /// <summary>Runs the registered ProblemDetails customization over a problem that holds only a status.</summary>
    private static string BackfilledCode(int status)
    {
        var customize = Provider.GetRequiredService<IOptions<ProblemDetailsOptions>>().Value.CustomizeProblemDetails!;
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status };
        customize(new ProblemDetailsContext
        {
            HttpContext = new DefaultHttpContext { RequestServices = Provider },
            ProblemDetails = problem,
        });

        return (string)problem.Extensions["code"]!;
    }

    [Fact]
    public void Backfill_ShouldEmitOnlyCodesFromTheVocabulary()
    {
        var vocabulary = Enum.GetNames<AppErrorType>().Concat(TransportCodes).ToHashSet(StringComparer.Ordinal);

        for (var status = 400; status <= 599; status++)
            vocabulary.Should().Contain(BackfilledCode(status), $"status {status} must carry a vocabulary code");
    }

    [Fact]
    public void Backfill_ShouldUseTheAppErrorTypeName_ForEveryStatusAnAppErrorTypeOwns()
    {
        var mapper = new ErrorHttpStatusCodeMapper();
        var owners = Enum.GetValues<AppErrorType>()
            .GroupBy(type => mapper.ToStatusCode(AppError.Of(type, "probe")), type => type.ToString());

        foreach (var owned in owners)
            owned.Should().Contain(BackfilledCode(owned.Key), $"status {owned.Key} belongs to {string.Join("/", owned)}");
    }

    [Theory]
    [InlineData(405, "MethodNotAllowed")]
    [InlineData(408, "HttpError")]
    public void Backfill_ShouldUseATransportCode_ForAStatusNoAppErrorTypeOwns(int status, string expected)
        => BackfilledCode(status).Should().Be(expected);

    [Theory]
    [InlineData("/status")]
    [InlineData("/app-error")]
    public async Task ProblemDetails_ShouldCarryTheBareTraceId(string path)
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        string? observed = null;
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddHttpProblemDetails();
        await using var app = builder.Build();
        app.UseHttpProblemDetails();
        app.MapGet("/status", () =>
        {
            observed = Activity.Current?.TraceId.ToHexString();
            return Results.StatusCode(StatusCodes.Status404NotFound);
        });
        app.MapGet("/app-error", IResult () =>
        {
            observed = Activity.Current?.TraceId.ToHexString();
            throw new AppException(AppErrorFactory.NotFound("missing"));
        });
        await app.StartAsync();

        using var client = app.GetTestClient();
        using var response = await client.GetAsync(path);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var traceId = body.RootElement.GetProperty("traceId").GetString();
        observed.Should().NotBeNull("the host starts an activity for the request");
        traceId.Should().MatchRegex("^[0-9a-f]{32}$", "the bare trace id is what the logs render, not the traceparent");
        traceId.Should().Be(observed);
        Regex.IsMatch(traceId!, "^[0-9a-f]{32}$").Should().BeTrue();
    }
}
