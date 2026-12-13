using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using WoD.Sdk.Beta.Be.Http.Resilience.Extensions;

namespace WoD.Sdk.Beta.Be.Http.Resilience;

/// <summary>Applies the SDK's standard resilience pipeline to an outbound <see cref="IHttpClientBuilder"/>.</summary>
public static class HttpResilienceBuilderExtensions
{
    /// <summary>Adds the standard resilience handler (retry, circuit breaker, and timeouts) tuned from <see cref="HttpResilienceOptions"/>, over <c>Microsoft.Extensions.Http.Resilience</c>.</summary>
    /// <remarks>
    /// Replaces every resilience or hedging handler already on the client, including the one <c>AddApiDefaults</c> adds when
    /// <c>OutboundHttpDefaults</c> is on, so attempts never multiply. Not meant to be chained with another SDK helper on one client: the last one wins.
    /// </remarks>
    /// <param name="builder">The HTTP client builder to extend.</param>
    /// <param name="configure">Optional override of the SDK resilience defaults.</param>
    public static IHttpClientBuilder AddSdkResilience(
        this IHttpClientBuilder builder,
        Action<HttpResilienceOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new HttpResilienceOptions();
        configure?.Invoke(options);
        options.Validate();

        // Replace, never stack: the host defaults (or an earlier call) already put a retry layer on this client, and two layers multiply the attempts.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is [Experimental] in Microsoft.Extensions.Http.Resilience and is the only way to drop a pipeline another call added; ApiDefaultsOutboundHttpTests fail if it changes.
        builder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        builder.AddStandardResilienceHandler(handler =>
        {
            // The underlying strategy requires at least one configured retry.
            // Zero is the SDK's supported single-attempt mode, enforced below.
            handler.Retry.MaxRetryAttempts = Math.Max(1, options.MaxRetryAttempts);
            handler.Retry.Delay = options.RetryDelay;
            handler.AttemptTimeout.Timeout = options.AttemptTimeout;
            handler.TotalRequestTimeout.Timeout = options.TotalRequestTimeout;
            handler.CircuitBreaker.SamplingDuration = options.CircuitBreakerSamplingDuration;
            handler.CircuitBreaker.FailureRatio = options.CircuitBreakerFailureRatio;

            var shouldHandleTransient = handler.Retry.ShouldHandle;
            handler.Retry.ShouldHandle = async arguments =>
            {
                if (options.MaxRetryAttempts == 0 || arguments.Context.CancellationToken.IsCancellationRequested)
                    return false;

                var request = arguments.Context.GetRequestMessage()
                              ?? arguments.Outcome.Result?.RequestMessage;
                if (request is null
                    || !request.IsReplaySafe(options.UnsafeRequestReplaySelector))
                    return false;

                return await shouldHandleTransient(arguments).ConfigureAwait(false);
            };
        });

        return builder;
    }
}
