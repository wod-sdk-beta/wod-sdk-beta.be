using Microsoft.Extensions.Hosting;

namespace WoD.Sdk.Beta.Be.Messaging.Reliability;

/// <summary>Refuses to start a host whose opted-in messaging features nothing can serve, naming every one at once.</summary>
/// <remarks>
///   - StartingAsync runs before any hosted service's StartAsync, so no consumer starts first
///   - every other lifecycle member does nothing
/// </remarks>
internal sealed class MessagingRequirementCheck(IServiceProvider services, IEnumerable<MessagingRequirement> requirements) : IHostedLifecycleService
{
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        var refusals = requirements.Select(requirement => requirement.Refusal(services)).Where(text => text is not null).ToList();
        return refusals.Count == 0
            ? Task.CompletedTask
            : throw new InvalidOperationException(string.Join(Environment.NewLine, refusals));
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
