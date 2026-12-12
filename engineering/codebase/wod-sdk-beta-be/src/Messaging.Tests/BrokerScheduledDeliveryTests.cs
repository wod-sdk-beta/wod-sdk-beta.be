using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;
using Testcontainers.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.Buses;
using WoD.Sdk.Beta.Be.Messaging.InMemory;
using WoD.Sdk.Beta.Be.Messaging.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Messaging.Services;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// Retries, delayed publishes and saga timeouts on a real RabbitMQ through the EF scheduled-message store on a real Postgres, on the real clock.
/// RabbitMQ holds a message until an instant only through the store, so every wait here is the store's row plus the relay's poll.
/// </summary>
/// <remarks>
///   - two hosts in one test stand for two services: <c>svc-a</c> and <c>svc-b</c>, each its own queue through <c>TopologyOptions.SharedEndpointName</c>, both handling the one probe event
///   - every test gets its own RabbitMQ container, so a queue name never carries messages over from another test
/// </remarks>
public sealed class BrokerScheduledDeliveryTests(PostgresOutboxFixture fixture) : IClassFixture<PostgresOutboxFixture>, IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder().Build();
    private readonly List<IHost> _hosts = [];

    public async Task InitializeAsync()
    {
        await Task.WhenAll(_rabbit.StartAsync(), fixture.ResetAsync());
    }

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            try
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await host.StopAsync(stop.Token); // a failed assertion must not leave a consumer or the relay running into the container's disposal
            }
            catch (OperationCanceledException)
            {
                // a host that is already stopped, or too slow to stop, is not this test's failure
            }

            host.Dispose();
        }

        await _rabbit.DisposeAsync();
    }

    // With the endpoint-name keys bound, the retry rides svc-a's own routing key and svc-b's queue never gets it. With them off, the retry keeps the shared
    // routing key, so both queues get it and the target-endpoint header alone keeps svc-b from handling it: that case is the guard's, the other the addressing's.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delayed_retry_on_rabbitmq_reaches_only_the_failing_endpoint(bool bindEndpointNameKeys)
    {
        var a = new BrokerProbe(failures: 2);
        var b = new BrokerProbe();
        var bOutcomes = new BrokerOutcomes(); // a retry svc-b dropped as a duplicate would never reach its handler, so b.Runs cannot see it
        await StartHostAsync("svc-a", a, afterBus: services => services.AddDelayedEventRetry(o => o.Retry = Budget(3)), bindEndpointNameKeys: bindEndpointNameKeys);
        var publisher = await StartHostAsync(
            "svc-b",
            b,
            beforeBus: services => services.AddSingleton<IMessagingMetricsService>(bOutcomes),
            afterBus: services => services.AddDelayedEventRetry(o => o.Retry = Budget(3)),
            bindEndpointNameKeys: bindEndpointNameKeys);
        await WaitForConsumerAsync("svc-a");
        await WaitForConsumerAsync("svc-b");

        await publisher.Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "retry" }, new PublishOptions { MessageId = "retry-" + Guid.NewGuid().ToString("N") });

        (await BrokerTestSupport.WaitUntilAsync(() => a.Runs.Count >= 3, Timeout)).Should().BeTrue("svc-a fails twice, and each failure comes back through the store");
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue("a relayed row is deleted");
        await Task.Delay(TimeSpan.FromSeconds(1.5)); // anything wrongly sent on to svc-b, or a fourth attempt, would have arrived by now

        a.Runs.Should().HaveCount(3);
        a.Runs.Select(run => run.DeliveryCount).Should().Equal(1, 2, 3); // the count rides the wire across both hops
        a.Runs.Select(run => run.MessageId).Distinct().Should().ContainSingle();
        b.Runs.Should().HaveCount(1); // svc-b succeeded on the first delivery and never saw a retry

        // svc-a's two retries: absent from svc-b's queue when addressed by key, and skipped by the guard (never Duplicate) when they fan out to it.
        var retriesAtB = bindEndpointNameKeys ? Array.Empty<ConsumeOutcome>() : [ConsumeOutcome.Ignored, ConsumeOutcome.Ignored];
        bOutcomes.Outcomes.Should().BeEquivalentTo([ConsumeOutcome.Success, .. retriesAtB], "one delivery handled at svc-b, no retry dropped as a Duplicate, none handled");
    }

    [Fact]
    public async Task Delayed_retry_on_rabbitmq_dead_letters_after_max_attempts()
    {
        var probe = new BrokerProbe(int.MaxValue);
        await StartHostAsync("svc-a", probe, afterBus: services => services.AddDelayedEventRetry(o => o.Retry = Budget(3)));
        await WaitForConsumerAsync("svc-a");

        await _hosts[0].Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "poison" }, new PublishOptions { MessageId = "poison-" + Guid.NewGuid().ToString("N") });

        (await BrokerTestSupport.WaitUntilAsync(async () => await DeadLetterCountAsync() >= 1, Timeout)).Should().BeTrue("the third failure spends the budget and dead-letters");
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue();
        await Task.Delay(TimeSpan.FromSeconds(1.5)); // a fourth attempt would have arrived by now

        probe.Runs.Should().HaveCount(3);
        probe.Runs.Select(run => run.DeliveryCount).Should().Equal(1, 2, 3);
        (await DeadLetterCountAsync()).Should().Be(1); // the native DLQ: this host registers no dead-letter store
    }

    [Fact]
    public async Task Delayed_retry_on_rabbitmq_dead_letters_into_the_store_after_max_attempts()
    {
        var probe = new BrokerProbe(int.MaxValue);
        await StartHostAsync(
            "svc-a",
            probe,
            afterBus: services =>
            {
                services.AddDelayedEventRetry(o => o.Retry = Budget(3));
                services.AddEfDeadLetterStore<OutboxInboxTestDbContext>();
            });
        await WaitForConsumerAsync("svc-a");
        var id = "poison-" + Guid.NewGuid().ToString("N");

        await _hosts[0].Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "poison" }, new PublishOptions { MessageId = id });

        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.DeadLetterRowCountAsync(fixture) == 1, Timeout)).Should().BeTrue("the third failure spends the budget and dead-letters into the store");
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue();
        await Task.Delay(TimeSpan.FromSeconds(1.5)); // a fourth attempt would have arrived by now

        probe.Runs.Should().HaveCount(3);
        probe.Runs.Select(run => run.DeliveryCount).Should().Equal(1, 2, 3);
        await using var context = fixture.NewContext();
        var row = await context.Set<DeadLetterMessageEntity>().SingleAsync();
        row.MessageId.Should().Be(id);
        row.Endpoint.Should().Be("svc-a");
        (await DeadLetterCountAsync()).Should().Be(0); // the native DLQ stays empty: the store took it
    }

    [Fact]
    public async Task Second_level_retry_on_rabbitmq_promotes_through_the_store()
    {
        var probe = new BrokerProbe(failures: 1);
        await StartHostAsync(
            "svc-a",
            probe,
            afterBus: services =>
            {
                services.Configure<InMemoryEventBusOptions>(o => o.Retry = Budget(1)); // one first-level attempt, so the first failure spends it
                services.AddSecondLevelEventRetry(o => o.UseTiers(TimeSpan.FromSeconds(1)));
            });
        await WaitForConsumerAsync("svc-a");

        await _hosts[0].Services.GetRequiredService<IEventBus>().PublishAsync(new BrokerProbeEvent { Value = "tiered" }, new PublishOptions { MessageId = "tier-" + Guid.NewGuid().ToString("N") });

        (await BrokerTestSupport.WaitUntilAsync(() => probe.Runs.Count >= 2, Timeout)).Should().BeTrue("the promoted copy comes back through the store");
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue();
        await Task.Delay(TimeSpan.FromSeconds(1.5)); // a second promotion would have arrived by now

        var runs = probe.Runs.ToArray();
        runs.Should().HaveCount(2);
        runs[0].Headers.Should().NotContainKey(SecondLevelRetryHeaderConstants.Tier);
        runs[1].Headers.Should().Contain(SecondLevelRetryHeaderConstants.Tier, "1");
        (runs[1].At - runs[0].At).Should().BeGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(950)); // the tier's 1 s, less the clock's granularity
    }

    [Fact]
    public async Task A_delayed_publish_on_rabbitmq_is_held_until_due()
    {
        var delay = TimeSpan.FromSeconds(2);
        var probe = new BrokerProbe();
        await StartHostAsync("svc-a", probe);
        await WaitForConsumerAsync("svc-a");
        var bus = _hosts[0].Services.GetRequiredService<IEventBus>();

        var publishedAt = DateTimeOffset.UtcNow;
        await bus.PublishAsync(new BrokerProbeEvent { Value = "later" }, new PublishOptions { MessageId = "later-" + Guid.NewGuid().ToString("N"), Delay = delay });

        (await BrokerTestSupport.ScheduledCountAsync(fixture)).Should().Be(1); // held in the store, not on the broker
        (await BrokerTestSupport.WaitUntilAsync(() => probe.Runs.Count >= 1, Timeout)).Should().BeTrue();

        // The stored instant keeps microseconds, so a delivery can precede the delay by a hair of rounding; a dropped delay would be 2 s early.
        (probe.Runs.Single().At - publishedAt).Should().BeGreaterThanOrEqualTo(delay - TimeSpan.FromMilliseconds(10));
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue();
    }

    [Fact]
    public async Task A_saga_timeout_fires_after_the_scheduling_host_stops()
    {
        var shared = new InMemorySagaRepository<OrderSagaState>(TimeProvider.System);
        var orderId = "order-" + Guid.NewGuid().ToString("N");
        var hostA = await StartHostAsync("svc-a", null, beforeBus: services => AddSagaOver(services, shared));
        await WaitForConsumerAsync("svc-a");

        await hostA.Services.GetRequiredService<IEventBus>().PublishAsync(new OrderPlaced { OrderId = orderId, Total = 10m });

        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 1, Timeout)).Should().BeTrue("the saga stored its timeout through the bus");
        DateTimeOffset dueAt;
        await using (var context = fixture.NewContext())
            dueAt = (await context.Set<ScheduledMessageEntity>().SingleAsync()).DueAt;

        await hostA.StopAsync();
        DateTimeOffset.UtcNow.Should().BeBefore(dueAt, "the scheduling host has to be gone before the timeout is due, or the test shows nothing");
        (await shared.LoadAsync(orderId, CancellationToken.None))!.CurrentState.Should().Be(QuickOrderStateMachine.AwaitingPayment);

        // A new process of the same service: it never saw the order, and learns of the timeout through the store and the broker alone.
        await StartHostAsync("svc-a", null, beforeBus: services => AddSagaOver(services, shared));

        (await BrokerTestSupport.WaitUntilAsync(async () => (await shared.LoadAsync(orderId, CancellationToken.None))!.CurrentState == QuickOrderStateMachine.Overdue, Timeout))
            .Should().BeTrue("the second host's relay sends the due timeout and its saga consumes it");
        DateTimeOffset.UtcNow.Should().BeOnOrAfter(dueAt);
        (await BrokerTestSupport.WaitUntilAsync(async () => await BrokerTestSupport.ScheduledCountAsync(fixture) == 0, Timeout)).Should().BeTrue();
    }

    private static RetryConfig Budget(int maxAttempts) => new() { MaxAttempts = maxAttempts, Backoff = BackoffKind.None };

    private static void AddSagaOver(IServiceCollection services, InMemorySagaRepository<OrderSagaState> shared)
    {
        services.AddSaga<QuickOrderStateMachine, OrderSagaState>(); // before the bus: the topology reads the handlers the saga adds
        services.Replace(ServiceDescriptor.Singleton<ISagaRepository<OrderSagaState>>(shared));
    }

    /// <summary>Starts a host that consumes <paramref name="endpoint"/> and keeps its scheduled messages in the shared store.</summary>
    /// <param name="endpoint">The service's queue, set as <c>TopologyOptions.SharedEndpointName</c>.</param>
    /// <param name="probe">The host's probe, or none for a host that handles no probe event.</param>
    /// <param name="beforeBus">Registrations that must precede the bus, which reads the handlers (sagas).</param>
    /// <param name="afterBus">Registrations that follow the bus, which owns the retry defaults they read.</param>
    /// <param name="bindEndpointNameKeys">Whether the topology binds the queue under its own name, which a retry addressed to the endpoint then rides alone.</param>
    private async Task<IHost> StartHostAsync(
        string endpoint,
        BrokerProbe? probe,
        Action<IServiceCollection>? beforeBus = null,
        Action<IServiceCollection>? afterBus = null,
        bool bindEndpointNameKeys = true)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        if (probe is not null)
            builder.Services.AddSingleton(probe);

        beforeBus?.Invoke(builder.Services);
        builder.Services.AddRabbitMqEventBus(
            o =>
            {
                o.ConnectionString = _rabbit.GetConnectionString();
                o.DeadLetterQueue = "dlq";
            },
            typeof(BrokerProbeHandler).Assembly);
        builder.Services.AddMessageTopology(
            o =>
            {
                o.SharedEndpointName = endpoint;
                o.BindEndpointNameKeys = bindEndpointNameKeys;
            });
        builder.Services.AddScheduledStore(fixture);
        afterBus?.Invoke(builder.Services);

        var host = builder.Build();
        _hosts.Add(host);
        await host.StartAsync();
        return host;
    }

    /// <summary>Waits until the queue exists with a consumer on it: its bindings are made before the consumer attaches, so a publish after this is routed.</summary>
    private async Task WaitForConsumerAsync(string queue)
    {
        var factory = new ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        var attached = await BrokerTestSupport.WaitUntilAsync(
            async () =>
            {
                try
                {
                    await using var channel = await connection.CreateChannelAsync();
                    return (await channel.QueueDeclarePassiveAsync(queue)).ConsumerCount > 0;
                }
                catch (Exception)
                {
                    return false; // not declared yet: the passive declare closes its channel
                }
            },
            Timeout);
        attached.Should().BeTrue($"queue {queue} needs a consumer before the test publishes");
    }

    private async Task<uint> DeadLetterCountAsync()
    {
        var factory = new ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) };
        await using var connection = await factory.CreateConnectionAsync();
        try
        {
            await using var channel = await connection.CreateChannelAsync();
            return (await channel.QueueDeclarePassiveAsync("dlq")).MessageCount;
        }
        catch (Exception)
        {
            return 0; // the adapter declares the queue on start
        }
    }

    /// <summary>The saga under test: <see cref="OrderStateMachine"/> with a window short enough to wait out, ending in a state the test can read instead of finalizing.</summary>
    public sealed class QuickOrderStateMachine : SagaStateMachine<OrderSagaState>
    {
        /// <summary>Holds the state that waits for payment.</summary>
        public const string AwaitingPayment = "awaiting-payment";

        /// <summary>Holds the state the timeout moves the instance to; the instance stays in the repository, so a test can read it.</summary>
        public const string Overdue = "overdue";

        /// <summary>Holds how long the instance waits for payment; long enough for the scheduling host to stop first, short enough to wait out.</summary>
        public static readonly TimeSpan PaymentWindow = TimeSpan.FromSeconds(8);

        /// <summary>Declare the behaviour.</summary>
        public QuickOrderStateMachine()
        {
            Initially(
                When<OrderPlaced>(e => e.OrderId)
                    .Then(context => context.Saga.Total = context.Message.Total)
                    .Schedule(PaymentWindow, context => new PaymentOverdue { OrderId = context.CorrelationId })
                    .TransitionTo(AwaitingPayment));

            During(AwaitingPayment, When<PaymentOverdue>().TransitionTo(Overdue));
        }
    }
}
