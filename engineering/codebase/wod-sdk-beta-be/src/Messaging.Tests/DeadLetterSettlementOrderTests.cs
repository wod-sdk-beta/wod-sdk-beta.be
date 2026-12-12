using System.Collections.Concurrent;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Messaging.InMemory;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// The order in which the consume pipeline settles a dead letter when a durable store is registered: the store write first, the broker acknowledged only afterwards,
/// and the transport's own dead-letter queue, never an acknowledge, when the store refuses the write.
/// </summary>
/// <remarks>
///   - no broker: a scripted receive context and a store whose write waits on a gate the test releases, so each assertion is made while the write is still pending
///   - the store and the context append to one ordered log, so the order is read from it rather than inferred from timing
/// </remarks>
public sealed class DeadLetterSettlementOrderTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task The_broker_is_acknowledged_only_after_the_durable_store_write_completes()
    {
        var log = new SettlementLog();
        var store = new GatedDurableDeadLetterStore(log, failWrite: false);
        var context = new RecordingReceiveContext(log);
        await using var run = await StartAsync(context, store);

        await store.WriteStarted.WaitAsync(Timeout);
        context.Acknowledged.Should().Be(0, "the store write has not finished, so a crash now must leave the message on the broker");
        context.DeadLettered.Should().Be(0);

        store.ReleaseWrite();
        await run.Transport.Delivered.WaitAsync(Timeout);

        log.Entries.Should().Equal("store-write-started", "store-write-completed", "acknowledge");
        context.DeadLettered.Should().Be(0, "the store took it, so the transport's own dead-letter queue is not used");
    }

    [Fact]
    public async Task A_failed_store_write_dead_letters_natively_and_does_not_acknowledge_before_that_completes()
    {
        var log = new SettlementLog();
        var store = new GatedDurableDeadLetterStore(log, failWrite: true);
        var context = new RecordingReceiveContext(log);
        await using var run = await StartAsync(context, store);

        await store.WriteStarted.WaitAsync(Timeout);
        context.Acknowledged.Should().Be(0, "the store write is pending");

        store.ReleaseWrite(); // the write now throws
        await context.DeadLetterStarted.WaitAsync(Timeout);
        context.Acknowledged.Should().Be(0, "the native dead letter is the settlement and it has not completed, so the message must not be acknowledged");

        context.ReleaseDeadLetter();
        await run.Transport.Delivered.WaitAsync(Timeout);

        log.Entries.Should().Equal("store-write-started", "store-write-failed", "native-dead-letter-started", "native-dead-letter-completed");
        context.Acknowledged.Should().Be(0, "a message the transport dead-lettered is settled and is not acknowledged on top of it");
    }

    private static async Task<Run> StartAsync(RecordingReceiveContext context, GatedDurableDeadLetterStore store)
    {
        var transport = new ScriptedReceiveTransport(context);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(BoomHandler).Assembly);
        builder.Services.Configure<InMemoryEventBusOptions>(options => options.Retry = new RetryConfig { MaxAttempts = 1, Backoff = BackoffKind.None }); // one attempt, so the failure dead-letters at once
        builder.Services.Replace(ServiceDescriptor.Singleton<IReceiveTransport>(transport));
        builder.Services.Replace(ServiceDescriptor.Singleton<IDeadLetterRepository>(store));
        var host = builder.Build();
        var run = new Run(host, transport, store, context);
        await host.StartAsync();
        return run;
    }

    /// <summary>A started host, released and stopped however the test ends: a gate left shut would hold the pipeline, and so the host's stop, open.</summary>
    private sealed class Run(IHost host, ScriptedReceiveTransport transport, GatedDurableDeadLetterStore store, RecordingReceiveContext context) : IAsyncDisposable
    {
        public ScriptedReceiveTransport Transport { get; } = transport;

        public async ValueTask DisposeAsync()
        {
            store.ReleaseWrite();
            context.ReleaseDeadLetter();
            try
            {
                using var stop = new CancellationTokenSource(Timeout);
                await host.StopAsync(stop.Token);
            }
            catch (OperationCanceledException)
            {
                // a host too slow to stop is not this test's failure
            }

            host.Dispose();
        }
    }

    /// <summary>The ordered record of what the store and the receive context were asked to do.</summary>
    private sealed class SettlementLog
    {
        private readonly ConcurrentQueue<string> _entries = new();

        public IReadOnlyCollection<string> Entries => _entries;

        public void Add(string entry) => _entries.Enqueue(entry);
    }

    /// <summary>A receive context that records its settlement calls; its native dead-letter waits on a gate while one is held.</summary>
    private sealed class RecordingReceiveContext(SettlementLog log) : ReceiveContext
    {
        private readonly TaskCompletionSource _deadLetterStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _deadLetterGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _acknowledged;
        private int _deadLettered;

        public int Acknowledged => Volatile.Read(ref _acknowledged);

        public int DeadLettered => Volatile.Read(ref _deadLettered);

        public Task DeadLetterStarted => _deadLetterStarted.Task;

        public override EventEnvelopeModel Envelope { get; } = new()
        {
            MessageId = "settlement-order-1",
            Body = new BoomEvent { Value = "boom" },
            BodyType = typeof(BoomEvent),
            Destination = nameof(BoomEvent),
        };

        public void ReleaseDeadLetter() => _deadLetterGate.TrySetResult();

        public override ValueTask AcknowledgeAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _acknowledged);
            log.Add("acknowledge");
            return ValueTask.CompletedTask;
        }

        public override async ValueTask DeadLetterAsync(string reason, Exception? exception, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _deadLettered);
            log.Add("native-dead-letter-started");
            _deadLetterStarted.TrySetResult();
            await _deadLetterGate.Task.WaitAsync(cancellationToken);
            log.Add("native-dead-letter-completed");
        }
    }

    /// <summary>A store that survives a restart in name only: its write waits on a gate, then completes or throws as asked.</summary>
    private sealed class GatedDurableDeadLetterStore(SettlementLog log, bool failWrite) : IDurableDeadLetterRepository
    {
        private readonly TaskCompletionSource _writeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _writeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task WriteStarted => _writeStarted.Task;

        public void ReleaseWrite() => _writeGate.TrySetResult();

        public async ValueTask DeadLetterAsync(DeadLetterRecord record, CancellationToken cancellationToken)
        {
            log.Add("store-write-started");
            _writeStarted.TrySetResult();
            await _writeGate.Task.WaitAsync(cancellationToken);
            if (failWrite)
            {
                log.Add("store-write-failed");
                throw new InvalidOperationException("the store refused the write");
            }

            log.Add("store-write-completed");
        }

        public IAsyncEnumerable<DeadLetterRecord> ReadAsync(string source, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask ReplayAsync(string messageId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public IAsyncEnumerable<DeadLetterRecord> QueryAsync(DeadLetterQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<DeadLetterRecord?> FindAsync(string messageId, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> UpdateAsync(DeadLetterRecord record, CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> RemoveAsync(string messageId, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
