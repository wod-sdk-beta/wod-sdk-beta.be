using System.Text.Json;
using AwesomeAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using WoD.Sdk.Beta.Be.Web.ErrorMapping;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;
using WoD.Sdk.Beta.Be.Web.ProblemDetails;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.ExceptionHandling;

/// <summary>The handler in the <c>AddAppExceptionHandling</c> chain answers a bad request with its own status and a matching code, not the 500 fallback.</summary>
/// <remarks>The handler runs on its own here: the framework resets the response status before the chain, so only a direct call shows that the handler sets it.</remarks>
public sealed class BadHttpRequestExceptionHandlerTests
{
    [Theory]
    [InlineData(413, "PayloadTooLarge")]
    [InlineData(415, "UnsupportedMediaType")]
    [InlineData(400, "Validation")]
    public async Task Handler_ShouldAnswerTheStatusAndCode_OfTheBadRequest(int status, string code)
    {
        await using var provider = new ServiceCollection().AddLogging().AddHttpProblemDetails().BuildServiceProvider();
        var context = new DefaultHttpContext { RequestServices = provider };
        using var body = new MemoryStream();
        context.Response.Body = body;
        var handler = new BadHttpRequestExceptionHandler(
            new AppErrorProblemDetailsFactory(new ErrorHttpStatusCodeMapper(), new ErrorMessageMapper(), new FieldErrorMessageMapper()),
            provider.GetRequiredService<IProblemDetailsService>(),
            NullLogger<BadHttpRequestExceptionHandler>.Instance);

        var handled = await handler.TryHandleAsync(context, new BadHttpRequestException("a wire parser message", status), CancellationToken.None);

        handled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(status);
        body.Position = 0;
        using var problem = await JsonDocument.ParseAsync(body);
        problem.RootElement.GetProperty("status").GetInt32().Should().Be(status);
        problem.RootElement.GetProperty("code").GetString().Should().Be(code);
        problem.RootElement.GetProperty("detail").GetString().Should().NotContain("wire parser", "the parser's words stay out of the response");
    }
}
