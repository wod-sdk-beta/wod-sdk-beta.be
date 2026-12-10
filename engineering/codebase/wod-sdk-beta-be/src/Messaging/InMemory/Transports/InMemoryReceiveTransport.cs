using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.InMemory.Transports;

/// <summary>Transports envelopes from the in-memory channel into the pipeline until the host stops.</summary>
internal sealed class InMemoryReceiveTransport(InMemoryEventChannel channel, IDeadLetterRepository deadLetters, TimeProvider timeProvider) : IReceiveTransport
{
    public async ValueTask StartAsync(Func<ReceiveContext, CancellationToken, ValueTask> onMessage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onMessage);
        try
        {
            await foreach (var envelope in channel.Reader.ReadAllAsync(cancellationToken))
                await onMessage(new InMemoryReceiveContext(envelope, deadLetters, timeProvider), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // graceful shutdown
        }
    }

    public ValueTask StopAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
}
