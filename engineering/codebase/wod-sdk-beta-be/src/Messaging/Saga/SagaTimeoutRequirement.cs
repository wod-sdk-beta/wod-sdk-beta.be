using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Reliability;

namespace WoD.Sdk.Beta.Be.Messaging.Saga;

/// <summary>A saga that schedules timeouts needs a transport that delays or a scheduler: the host refuses to start without one.</summary>
internal sealed class SagaTimeoutRequirement(string sagaName) : MessagingRequirement
{
    public override string Key => sagaName;

    public override string? Refusal(IServiceProvider services)
        => !TransportDelays(services) && services.GetService<IDelayedDeliveryService>() is null
            ? $"The saga {sagaName} schedules timeouts, but transport {TransportName(services)} cannot delay a message and no IDelayedDeliveryService is registered. Call AddEfScheduledDelivery<TContext>()."
            : null;
}
