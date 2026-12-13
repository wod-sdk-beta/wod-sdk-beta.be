using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Foundation.Results;

namespace WoD.Sdk.Beta.Be.Mediator.Logging;

/// <summary>Traces a mediator request, logs its start and outcome at Debug, and marks a thrown or failed one as an error on the span.</summary>
/// <param name="logger">The logger that records request start, completion, and failure.</param>
public sealed partial class LoggingInterceptor<TRequest, TResponse>(ILogger<LoggingInterceptor<TRequest, TResponse>> logger)
    : IRequestInterceptor<TRequest, TResponse>
    where TRequest : notnull
{
    /// <inheritdoc />
    /// <param name="request">The request flowing through the pipeline.</param>
    /// <param name="nextStep">The continuation that invokes the next behavior or the handler.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    public async ValueTask<TResponse> HandleAsync(TRequest request, RequestHandlerDelegate<TResponse> nextStep, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(nextStep);

        var name = typeof(TRequest).Name;
        using var activity = MediatorDiagnosticConstants.Source.StartActivity(name, ActivityKind.Internal);
        if (activity?.IsAllDataRequested is true)
            activity.SetTag("request.type", typeof(TRequest).FullName ?? name);

        var sw = Stopwatch.StartNew();
        LogRequestStart(logger, name);

        TResponse response;
        try
        {
            response = await nextStep().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("exception.type", exception.GetType().FullName);
            LogRequestFailed(logger, name, sw.ElapsedMilliseconds, exception.GetType().Name);
            throw;
        }

        if (response is IResult { IsSuccess: false })
        {
            activity?.SetStatus(ActivityStatusCode.Error);
            if (FailureCode.Of(response) is { } code)
                activity?.SetTag("error.code", code);
        }

        LogRequestCompleted(logger, name, sw.ElapsedMilliseconds);
        return response;
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Debug, Message = "→ {Request}")]
    private static partial void LogRequestStart(ILogger logger, string request);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Debug, Message = "← {Request} in {ElapsedMs}ms")]
    private static partial void LogRequestCompleted(ILogger logger, string request, long elapsedMs);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Debug, Message = "✗ {Request} threw {ExceptionType} after {ElapsedMs}ms")]
    private static partial void LogRequestFailed(ILogger logger, string request, long elapsedMs, string exceptionType);

}
