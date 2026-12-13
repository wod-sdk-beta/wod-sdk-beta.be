using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Observability.Errors;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

namespace WoD.Sdk.Beta.Be.Web.ExceptionHandling;

/// <summary>Handles an <see cref="AppException"/> as an RFC 9457 ProblemDetails response.</summary>
public sealed class AppExceptionHandler(
    IAppErrorProblemDetailsFactory problemDetailsFactory,
    IProblemDetailsService problemDetailsService,
    ErrorRecordingService observer) : IExceptionHandler
{
    /// <inheritdoc/>
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (exception is not AppException appException)
        {
            return false;
        }

        var error = appException.Error;

        observer.Record(error, appException);

        var problem = problemDetailsFactory.Create(error, httpContext);
        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = appException,
            ProblemDetails = problem,
        }).ConfigureAwait(false);
    }
}
