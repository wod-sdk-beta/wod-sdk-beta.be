using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

namespace WoD.Sdk.Beta.Be.Web.ExceptionHandling;

/// <summary>Answers a request the client got wrong (<see cref="BadHttpRequestException"/>) with its own 400, 413 or 415 problem, not the 500 fallback.</summary>
/// <remarks>
///   - 413 is a payload-too-large problem, 415 an unsupported-media-type problem, any other status the validation problem
///   - the response never repeats the wire parser's message; the exception is logged at Information, as the client's mistake and not a server fault
/// </remarks>
internal sealed partial class BadHttpRequestExceptionHandler(
    IAppErrorProblemDetailsFactory problemDetailsFactory,
    IProblemDetailsService problemDetailsService,
    ILogger<BadHttpRequestExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (exception is not BadHttpRequestException request)
            return false;

        var error = request.StatusCode switch
        {
            StatusCodes.Status413PayloadTooLarge => AppErrorFactory.PayloadTooLarge(),
            StatusCodes.Status415UnsupportedMediaType => AppErrorFactory.UnsupportedMediaType(),
            _ => AppErrorFactory.Validation("The request could not be read."),
        };

        LogBadRequest(request.StatusCode, httpContext.Request.Method, httpContext.Request.Path.Value, request.Message);
        var problem = problemDetailsFactory.Create(error, httpContext);
        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = problem,
        }).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 7110, Level = LogLevel.Information, Message = "Bad request ({StatusCode}) on {Method} {Path}: {Reason}")]
    private partial void LogBadRequest(int statusCode, string method, string? path, string reason);
}
