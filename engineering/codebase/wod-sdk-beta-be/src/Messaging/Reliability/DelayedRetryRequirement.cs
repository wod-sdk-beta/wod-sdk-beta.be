using Microsoft.Extensions.DependencyInjection;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>Delayed retry needs a scheduler: the host refuses to start without one rather than holding the consumer slot in silence.</summary>
internal sealed class DelayedRetryRequirement : MessagingRequirement
{
    public override string? Refusal(IServiceProvider services)
        => services.GetRequiredService<DelayedRetryOptions>().Enabled && services.GetService<IDelayedDeliveryService>() is null
            ? NoScheduler(services, "delayed retry (AddDelayedEventRetry)", nameof(DelayedRetryOptions))
            : null;
}
