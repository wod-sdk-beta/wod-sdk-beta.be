using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>One opted-in feature's precondition, checked once when the host starts.</summary>
internal abstract class MessagingRequirement
{
    /// <summary>Tells two requirements of one type apart; a second registration with the same type and key is dropped.</summary>
    public virtual string Key => GetType().Name;

    /// <summary>Null when the feature can run here; else the refusal text, naming the feature and the registration that fixes it.</summary>
    /// <param name="services">The built provider.</param>
    public abstract string? Refusal(IServiceProvider services);

    /// <summary>The first registered transport's capabilities; null when none is registered.</summary>
    /// <param name="services">The built provider.</param>
    protected static ITransportCapabilities? Transport(IServiceProvider services)
        => services.GetServices<ITransportCapabilities>().FirstOrDefault();

    /// <summary>True when that transport delays natively (NativeDelay or NativeScheduling).</summary>
    /// <param name="services">The built provider.</param>
    protected static bool TransportDelays(IServiceProvider services)
        => Transport(services) is { } transport && (transport.NativeDelay || transport.NativeScheduling);

    /// <summary>The transport's name for a refusal text: its capabilities type name without the "Capabilities" suffix.</summary>
    /// <param name="services">The built provider.</param>
    protected static string TransportName(IServiceProvider services)
    {
        const string suffix = "Capabilities";
        var name = Transport(services)?.GetType().Name;
        return name is null ? "no transport" : name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal) ? name[..^suffix.Length] : name;
    }

    /// <summary>The refusal of a retry tier that needs a scheduler: says the transport cannot hold a message only when it cannot delay natively.</summary>
    /// <param name="services">The built provider.</param>
    /// <param name="feature">The feature and the registration that opts into it.</param>
    /// <param name="optionsName">The options type whose Enabled flag opts out.</param>
    protected static string NoScheduler(IServiceProvider services, string feature, string optionsName)
    {
        var transport = TransportName(services);
        var cause = TransportDelays(services)
            ? $"no IDelayedDeliveryService is registered for transport {transport}"
            : $"transport {transport} cannot hold a message and no IDelayedDeliveryService is registered";
        return $"The {feature} has no scheduler: {cause}. Call AddEfScheduledDelivery<TContext>() or set {optionsName}.Enabled = false.";
    }
}
