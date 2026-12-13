using System.Diagnostics.Metrics;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testcontainers.Kafka;
using WoD.Sdk.Beta.Be.Messaging.Buses;
using WoD.Sdk.Beta.Be.Messaging.Kafka;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// A retry through the EF scheduled-message store on a real Kafka and Postgres, with every message on one shared topic (<c>RouteByDestination</c> off):
/// the retry reaches every consumer group, and only the group that failed handles it.
/// </summary>
public sealed class KafkaScheduledDeliveryTests(PostgresOutboxFixture fixture) : IClassFixture<PostgresOutboxFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(90);

    private readonly KafkaContainer _kafka = new KafkaBuilder().WithImage("confluentinc/cp-kafka:7.5.0").Build();
    private readonly List<IHost> _hosts = [];
    private readonly string _topic = "t-" + Guid.NewGuid().ToString("N");

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_kafka.StartAsync(), fixture.ResetAsync());
        await KafkaBrokerReadiness.EnsureTopicsAsync(_kafka.GetBootstrapAddress(), [_topic, "dlq-" + _topic], KafkaBrokerReadiness.TestTimeout, CancellationToken.None);
    }

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            try
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                await host.StopAsync(stop.Token); // a failed assertion must not leave a consume thread running into the container's disposal
            }
            catch (OperationCanceledException)
            {
                // a host that is already stopped, or too slow to stop, is not this test's failure
            }

            host.Dispose();
        }

        await _kafka.DisposeAsync();
    }

    // Two hosts, each with its own librdkafka consumer, producer and dead-letter producer, in one process: the shape the skipped
    // dead-letter test names as a native crash on macOS. Run here first; if the test host dies on this machine, this is the skip to use.
    [Fact]
    public async Task A_retry_on_one_shared_topic_is_skipped_by_the_other_group()
    {
        var topic = _topic;
        var ignored = 0L;
        using var listener = ListenForIgnored(topic, count => Interlocked.Add(ref ignored, count));
        var a = new BrokerProbe(failures: 1);
        var b = new BrokerProbe();
        await StartHostAsync("svc-a", topic, a);
        var publisher = await StartHostAsync("svc-b", topic, b);
        await Task.Delay(TimeSpan.FromSeconds(5)); // both consumer groups join and are assigned

        await publisher.Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "shared" }, new PublishOptions { MessageId = "shared-" + Guid.NewGuid().ToString("N") });

        (await BrokerTestSupport.WaitUntilAsync(() => a.Runs.Count >= 2, Timeout)).Should().BeTrue("svc-a fails once, and the retry comes back through the store");
        (await BrokerTestSupport.WaitUntilAsync(() => Interlocked.Read(ref ignored) >= 1, Timeout)).Should().BeTrue("svc-b receives the retry on the shared topic and skips it");
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue();
        await Task.Delay(TimeSpan.FromSeconds(2)); // a handled retry at svc-b, or a third attempt at svc-a, would have arrived by now

        a.Runs.Select(run => run.DeliveryCount).Should().Equal(1, 2);
        b.Runs.Should().HaveCount(1); // svc-b handled the original and only skipped the retry
        Interlocked.Read(ref ignored).Should().Be(1);
    }

    private async Task<IHost> StartHostAsync(string endpoint, string topic, BrokerProbe probe)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddSingleton(probe);
        builder.Services.AddKafkaEventBus(
            o =>
            {
                o.BootstrapServers = _kafka.GetBootstrapAddress();
                o.Topic = topic;
                o.GroupId = endpoint;
                o.DeadLetterTopic = "dlq-" + topic;
                o.RouteByDestination = false; // everything rides the one topic, so the target-endpoint header alone keeps a retry at its endpoint
            },
            typeof(BrokerProbeHandler).Assembly);
        builder.Services.AddMessageTopology(o => o.SharedEndpointName = endpoint);
        builder.Services.AddScheduledStore(fixture);
        builder.Services.AddDelayedEventRetry(o => o.Retry = new RetryConfig { MaxAttempts = 3, Backoff = BackoffKind.None });

        var host = builder.Build();
        _hosts.Add(host);
        await host.StartAsync();
        return host;
    }

    // The meter is one per container, so a listener by name sees both hosts; the topic is the destination of a Kafka delivery and is this test's alone.
    private static MeterListener ListenForIgnored(string topic, Action<long> onIgnored)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == MessagingMeterConstants.Name && instrument.Name == MessagingMeterConstants.ConsumedMessages)
                    meterListener.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
        {
            var onTopic = false;
            var isIgnored = false;
            foreach (var tag in tags)
            {
                if (tag.Key == "messaging.destination.name" && Equals(tag.Value, topic))
                    onTopic = true;
                if (tag.Key == "messaging.consume.outcome" && Equals(tag.Value, "ignored"))
                    isIgnored = true;
            }

            if (onTopic && isIgnored)
                onIgnored(measurement);
        });
        listener.Start();
        return listener;
    }
}
