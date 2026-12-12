using System.Diagnostics.Metrics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>A re-sent message names the endpoint it is meant for; a process that does not consume that endpoint skips it.</summary>
public sealed class TargetEndpointGuardTests
{
    [Fact]
    public async Task A_message_addressed_to_another_endpoint_is_acknowledged_and_not_handled()
    {
        var destination = "guard-" + Guid.NewGuid().ToString("N");
        var ignored = 0;
        using var listener = ListenForOutcome("ignored", destination, () => Interlocked.Increment(ref ignored));
        var context = new RecordingReceiveContext(Envelope(destination, target: "svc-b"));

        var collector = await DeliverAsync(context);

        collector.Count.Should().Be(0); // the handler never ran
        context.Acknowledged.Should().Be(1);
        context.DeadLettered.Should().Be(0);
        ignored.Should().Be(1);
    }

    [Fact]
    public async Task A_message_addressed_to_this_endpoint_is_handled()
    {
        var destination = "guard-" + Guid.NewGuid().ToString("N");
        var ignored = 0;
        using var listener = ListenForOutcome("ignored", destination, () => Interlocked.Increment(ref ignored));
        var context = new RecordingReceiveContext(Envelope(destination, target: "svc-a"));

        var collector = await DeliverAsync(context);

        collector.Count.Should().Be(1);
        context.Acknowledged.Should().Be(1);
        ignored.Should().Be(0);
    }

    [Fact]
    public async Task A_message_without_the_header_is_handled()
    {
        var context = new RecordingReceiveContext(Envelope("guard-" + Guid.NewGuid().ToString("N"), target: null));

        var collector = await DeliverAsync(context);

        collector.Count.Should().Be(1);
        context.Acknowledged.Should().Be(1);
    }

    private static EventEnvelopeModel Envelope(string destination, string? target) => new()
    {
        MessageId = "m-" + Guid.NewGuid().ToString("N"),
        Body = new PingEvent { Value = "guard" },
        BodyType = typeof(PingEvent),
        Destination = destination,
        Headers = target is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { [MessageHeaderConstants.TargetEndpoint] = target },
    };

    private static async Task<EventCollector> DeliverAsync(RecordingReceiveContext context)
    {
        var transport = new ScriptedReceiveTransport(context);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.AddMessageTopology(o => o.SharedEndpointName = "svc-a");
        builder.Services.Replace(ServiceDescriptor.Singleton<IReceiveTransport>(transport));
        using var host = builder.Build();

        await host.StartAsync();
        await transport.Delivered.WaitAsync(TimeSpan.FromSeconds(10));
        await host.StopAsync();

        return host.Services.GetRequiredService<EventCollector>();
    }

    // The meter is one per container, so a listener by name sees every host in the process; the destination keeps it to this test's message.
    private static MeterListener ListenForOutcome(string outcome, string destination, Action onMatch)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == MessagingMeterConstants.Name && instrument.Name == MessagingMeterConstants.ConsumedMessages)
                    meterListener.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var matches = false;
            var outcomeMatches = false;
            foreach (var tag in tags)
            {
                if (tag.Key == "messaging.destination.name" && Equals(tag.Value, destination))
                    matches = true;
                if (tag.Key == "messaging.consume.outcome" && Equals(tag.Value, outcome))
                    outcomeMatches = true;
            }

            if (matches && outcomeMatches)
                onMatch();
        });
        listener.Start();
        return listener;
    }

    private sealed class RecordingReceiveContext(EventEnvelopeModel envelope) : ReceiveContext
    {
        private int _acknowledged;
        private int _deadLettered;

        public int Acknowledged => _acknowledged;

        public int DeadLettered => _deadLettered;

        public override EventEnvelopeModel Envelope => envelope;

        public override ValueTask AcknowledgeAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _acknowledged);
            return ValueTask.CompletedTask;
        }

        public override ValueTask DeadLetterAsync(string reason, Exception? exception, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _deadLettered);
            return ValueTask.CompletedTask;
        }
    }
}
