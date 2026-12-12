using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.InMemory;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>The dead-letter admin needs a store that receives dead letters: on a broker that is a durable one, or the admin would always list nothing.</summary>
internal sealed class DeadLetterAdminRequirement : MessagingRequirement
{
    public override string? Refusal(IServiceProvider services)
    {
        if (services.GetService<IDeadLetterRepository>() is IDurableDeadLetterRepository)
            return null;

        // The in-memory transport writes its own dead letters into whatever store is registered; no transport at all has nothing to refuse.
        if (Transport(services) is null or InMemoryCapabilities)
            return null;

        return $"The dead-letter admin (AddDeadLetterAdmin) has no durable store: transport {TransportName(services)} settles dead letters into its own dead-letter queue, which the admin cannot read, so it would always list nothing. Call AddEfDeadLetterStore<TContext>().";
    }
}
