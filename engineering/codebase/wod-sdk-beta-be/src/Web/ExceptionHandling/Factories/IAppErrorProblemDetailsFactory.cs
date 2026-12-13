using Microsoft.AspNetCore.Http;
using WoD.Sdk.Beta.Be.Foundation.Errors;

namespace WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;

/// <summary>Defines ProblemDetails creation from application errors.</summary>
public interface IAppErrorProblemDetailsFactory
{
    /// <summary>Creates the ProblemDetails for an application error, carrying its <c>code</c> and the bare <c>traceId</c>; the response status stays the caller's to set from <see cref="Microsoft.AspNetCore.Mvc.ProblemDetails.Status"/>.</summary>
    /// <param name="error">The error to render.</param>
    /// <param name="httpContext">The current request context.</param>
    /// <returns>The rendered ProblemDetails.</returns>
    Microsoft.AspNetCore.Mvc.ProblemDetails Create(AppError error, HttpContext httpContext);
}
