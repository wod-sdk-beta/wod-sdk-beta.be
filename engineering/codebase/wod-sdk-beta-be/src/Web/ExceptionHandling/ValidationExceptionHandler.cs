using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using WoD.Sdk.Beta.Be.Foundation.Validation;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

namespace WoD.Sdk.Beta.Be.Web.ExceptionHandling;

/// <summary>Handles a <see cref="ValidationException"/> as validation ProblemDetails.</summary>
public sealed class ValidationExceptionHandler(
    IAppErrorProblemDetailsFactory problemDetailsFactory,
    IProblemDetailsService problemDetailsService) : IExceptionHandler
{
    /// <inheritdoc />
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        if (exception is not ValidationException validationException)
        {
            return false;
        }

        var problem = problemDetailsFactory.Create(validationException.ValidationError, httpContext);
        problem.Title = "One or more validation errors occurred.";
        httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;

        return await problemDetailsService.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = validationException,
            ProblemDetails = problem,
        }).ConfigureAwait(false);
    }
}
