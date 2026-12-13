using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using Polly;
using WoD.Sdk.Beta.Be.Http.Resilience;
using WoD.Sdk.Beta.Be.Http.Resilience.Extensions;

namespace WoD.Sdk.Beta.Be.Http.Hedging;

/// <summary>Applies the SDK's standard hedging pipeline to an outbound <see cref="IHttpClientBuilder"/>.</summary>
public static class HttpHedgingBuilderExtensions
{
    /// <summary>Adds the standard hedging handler (parallel attempt racing, per-endpoint circuit breaker, and timeouts) tuned from <see cref="HttpHedgingOptions"/>.</summary>
    /// <remarks>
    /// Alternative to <c>AddSdkResilience</c>: use hedging for latency-sensitive idempotent calls, sequential retry otherwise.
    /// Replaces every resilience or hedging handler already on the client, including the one <c>AddApiDefaults</c> adds when
    /// <c>OutboundHttpDefaults</c> is on, so attempts never multiply. Not meant to be chained with another SDK helper on one client: the last one wins.
    /// </remarks>
    /// <param name="builder">The HTTP client builder to extend.</param>
    /// <param name="configure">Optional override of the SDK hedging defaults.</param>
    public static IStandardHedgingHandlerBuilder AddSdkHedging(
        this IHttpClientBuilder builder,
        Action<HttpHedgingOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var options = new HttpHedgingOptions();
        configure?.Invoke(options);
        options.Validate();

        // Replace, never stack: a retry layer from the host defaults (or an earlier call) around the hedging pipeline multiplies the attempts.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is [Experimental] in Microsoft.Extensions.Http.Resilience and is the only way to drop a pipeline another call added; ApiDefaultsOutboundHttpTests fail if it changes.
        builder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001

        builder.AddHttpMessageHandler(() => new HedgingReplaySafetyHandler());

        var hedging = builder.AddStandardHedgingHandler();
        hedging.Configure(o =>
        {
            o.Hedging.MaxHedgedAttempts = options.MaxHedgedAttempts;
            o.Hedging.Delay = options.HedgingDelay;
            o.Hedging.DelayGenerator = arguments =>
            {
                var request = arguments.Context.GetRequestMessage();
                return ValueTask.FromResult(
                    request is not null
                    && request.IsReplaySafe(options.UnsafeRequestReplaySelector)
                        ? options.HedgingDelay
                        : Timeout.InfiniteTimeSpan);
            };
            o.TotalRequestTimeout.Timeout = options.TotalRequestTimeout;
            o.Endpoint.Timeout.Timeout = options.AttemptTimeout;
            o.Endpoint.CircuitBreaker.SamplingDuration = options.CircuitBreakerSamplingDuration;
            o.Endpoint.CircuitBreaker.FailureRatio = options.CircuitBreakerFailureRatio;

            var shouldHandleTransient = o.Hedging.ShouldHandle;
            o.Hedging.ShouldHandle = async arguments =>
            {
                if (arguments.Context.CancellationToken.IsCancellationRequested)
                    return false;

                var request = arguments.Context.GetRequestMessage()
                              ?? arguments.Outcome.Result?.RequestMessage;
                if (request is null
                    || !request.IsReplaySafe(options.UnsafeRequestReplaySelector))
                    return false;

                return await shouldHandleTransient(arguments).ConfigureAwait(false);
            };
        });

        return hedging;
    }

    private sealed class HedgingReplaySafetyHandler : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Content is StreamContent)
            {
                throw new InvalidOperationException(
                    "SDK hedging cannot clone StreamContent. Use AddSdkResilience for streaming requests.");
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
