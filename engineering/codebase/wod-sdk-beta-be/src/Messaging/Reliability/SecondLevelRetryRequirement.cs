using Microsoft.Extensions.DependencyInjection;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>Second-level retry needs a scheduler: the host refuses to start without one rather than leaving the tiers inactive.</summary>
internal sealed class SecondLevelRetryRequirement : MessagingRequirement
{
    public override string? Refusal(IServiceProvider services)
        => services.GetRequiredService<SecondLevelRetryOptions>().Enabled && services.GetService<IDelayedDeliveryService>() is null
            ? NoScheduler(services, "second-level retry (AddSecondLevelEventRetry)", nameof(SecondLevelRetryOptions))
            : null;
}
