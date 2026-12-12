using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Transport;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>A delayed retry goes back to the endpoint that failed, with the delivery count one higher, on every transport.</summary>
public sealed class DelayedRetryAddressingTests
{
    [Fact]
    public async Task The_scheduled_retry_is_addressed_to_the_failing_endpoint()
    {
        var scheduler = new RecordingScheduler();
        await using var harness = await StartAsync(scheduler, maxAttempts: 3, withTopology: true);

        await harness.Bus.PublishAsync(new RedeliveryProbeEvent { Value = "addressed" }, new PublishOptions { MessageId = "addr-" + Guid.NewGuid().ToString("N") });
        var scheduled = await scheduler.WaitForAsync(1);

        scheduled[0].Destination.Should().Be("svc-a"); // the topology binds the endpoint's own key
        scheduled[0].Headers.Should().Contain(MessageHeaderConstants.TargetEndpoint, "svc-a");
    }

    [Fact]
    public async Task The_first_failure_schedules_delivery_two()
    {
        var scheduler = new RecordingScheduler();
        await using var harness = await StartAsync(scheduler, maxAttempts: 3, withTopology: true);

        await harness.Bus.PublishAsync(new RedeliveryProbeEvent { Value = "count" }, new PublishOptions { MessageId = "count-" + Guid.NewGuid().ToString("N") });
        var scheduled = await scheduler.WaitForAsync(1);

        scheduled[0].DeliveryCount.Should().Be(2); // a fresh publish is delivery 1 on every transport
    }

    [Fact]
    public async Task Max_attempts_three_runs_the_handler_three_times_then_dead_letters()
    {
        await using var harness = await StartAsync(scheduler: null, maxAttempts: 3, withTopology: false);

        await harness.Bus.PublishAsync(new RedeliveryProbeEvent { Value = "budget" }, new PublishOptions { MessageId = "budget-" + Guid.NewGuid().ToString("N") });
        await harness.DeadLettered.WaitForAsync<RedeliveryProbeEvent>();
        await harness.WaitForIdleAsync();

        harness.Services.GetRequiredService<RedeliveryProbe>().Ids.Should().HaveCount(3);
    }

    private static Task<MessagingTestHarness> StartAsync(RecordingScheduler? scheduler, int maxAttempts, bool withTopology)
        => MessagingTestHarness.StartAsync(
            services =>
            {
                services.AddScannedHandlerDependencies();
                services.AddDelayedEventRetry(o => o.Retry = new RetryConfig { MaxAttempts = maxAttempts, Backoff = BackoffKind.None });
                if (withTopology)
                    services.AddMessageTopology(o => o.SharedEndpointName = "svc-a");
                if (scheduler is not null)
                    services.Replace(ServiceDescriptor.Singleton<IDelayedDeliveryService>(scheduler));
            },
            handlerAssemblies: [typeof(RedeliveryProbeHandler).Assembly]);

    private sealed class RecordingScheduler : IDelayedDeliveryService
    {
        private readonly ConcurrentQueue<EventEnvelopeModel> _scheduled = new();

        public ValueTask ScheduleAsync(EventEnvelopeModel envelope, DateTimeOffset notBeforeUtc, CancellationToken cancellationToken)
        {
            _scheduled.Enqueue(envelope);
            return ValueTask.CompletedTask;
        }

        public async Task<IReadOnlyList<EventEnvelopeModel>> WaitForAsync(int count)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (_scheduled.Count < count)
                await Task.Delay(20, cts.Token);

            return [.. _scheduled];
        }
    }
}
