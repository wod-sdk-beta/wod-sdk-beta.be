using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Foundation.Errors;
using WoD.Sdk.Beta.Be.Foundation.Results;
using WoD.Sdk.Beta.Be.Mediator.Result;
using WoD.Sdk.Beta.Be.Web.ExceptionHandling.Factories;
using HttpResult = Microsoft.AspNetCore.Http.IResult;

namespace WoD.Sdk.Beta.Be.Web.ExceptionHandling.Extensions;

/// <summary>Renders an <see cref="AppError"/> or a result carrier from a minimal-API endpoint as the SDK's problem details, as controllers do through <c>ToProblem</c>.</summary>
public static class MinimalApiResultExtensions
{
    /// <summary>Renders <paramref name="error"/> as SDK problem details: the registered factory decides the status, code, <c>traceId</c> and translation.</summary>
    /// <param name="error">The application error to render.</param>
    public static HttpResult ToProblemResult(this AppError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new AppErrorHttpResult(error);
    }

    /// <summary>Renders a value-less <paramref name="result"/>: <paramref name="onSuccess"/> on success, problem details on failure.</summary>
    /// <param name="result">The outcome to render.</param>
    /// <param name="onSuccess">Builds the success response.</param>
    public static HttpResult ToHttpResult(this Result result, Func<HttpResult> onSuccess)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(onSuccess);
        return result.Match(onSuccess, error => error.ToProblemResult());
    }

    /// <summary>Renders <paramref name="result"/>: <paramref name="onSuccess"/> with the value on success, problem details on failure.</summary>
    /// <typeparam name="T">The success value type.</typeparam>
    /// <param name="result">The outcome to render.</param>
    /// <param name="onSuccess">Builds the success response from the value.</param>
    public static HttpResult ToHttpResult<T>(this Result<T> result, Func<T, HttpResult> onSuccess)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(onSuccess);
        return result.Match(onSuccess, error => error.ToProblemResult());
    }

    /// <summary>Renders <paramref name="result"/>: <paramref name="onSuccess"/> with the payload on success, problem details on failure.</summary>
    /// <typeparam name="T">The success payload type.</typeparam>
    /// <param name="result">The outcome to render.</param>
    /// <param name="onSuccess">Builds the success response from the payload.</param>
    public static HttpResult ToHttpResult<T>(this AppResult<T> result, Func<T, HttpResult> onSuccess)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(onSuccess);
        return result.Match(success => onSuccess(success.Data), failure => failure.Error.ToProblemResult());
    }

    private sealed class AppErrorHttpResult(AppError error) : HttpResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            var problem = httpContext.RequestServices.GetRequiredService<IAppErrorProblemDetailsFactory>().Create(error, httpContext);
            httpContext.Response.StatusCode = problem.Status ?? StatusCodes.Status500InternalServerError;
            var writer = httpContext.RequestServices.GetService<IProblemDetailsService>();
            if (writer is not null
                && await writer.TryWriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem }))
            {
                return;
            }

            await httpContext.Response.WriteAsJsonAsync(problem, problem.GetType(), options: null, contentType: "application/problem+json");
        }
    }
}
