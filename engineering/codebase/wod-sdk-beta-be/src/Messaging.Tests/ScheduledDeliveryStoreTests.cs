using System.Diagnostics;
using System.IO.Compression;
using AwesomeAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Jobs.Core;
using WoD.Sdk.Beta.Be.Messaging.Buses;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;
using WoD.Sdk.Beta.Be.Messaging.Serialization;
using WoD.Sdk.Beta.Be.Messaging.Serialization.Serializers;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>The EF scheduled-message store and its relay against a real Postgres: due time, the stored envelope, the claim, backoff, parking, the retrying execution strategy and registration.</summary>
public sealed class ScheduledDeliveryStoreTests(PostgresOutboxFixture fixture) : IClassFixture<PostgresOutboxFixture>, IAsyncLifetime, IDisposable
{
    private readonly RecordingSendTransport _send = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly RecordingLoggerProvider _logs = new();

    public Task InitializeAsync() => fixture.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    public void Dispose() => _logs.Dispose();

    [Fact]
    public async Task A_scheduled_row_is_not_sent_before_it_is_due()
    {
        await using var provider = BuildProvider();
        await ScheduleAsync(provider, Envelope("m-later"), _time.GetUtcNow().AddMinutes(10));

        (await CountAsync()).Should().Be(1); // durable once ScheduleAsync returns
        (await RelayAsync(provider)).Should().Be(0);
        _send.Sent.Should().BeEmpty();

        _time.Advance(TimeSpan.FromMinutes(10));
        (await RelayAsync(provider)).Should().Be(1);
        _send.Sent.Should().ContainSingle().Which.MessageId.Should().Be("m-later");
    }

    [Theory]
    [InlineData(5, 30)] // +05:30
    [InlineData(-8, 0)] // -08:00
    [InlineData(14, 0)] // +14:00
    [InlineData(-3, -30)] // -03:30
    public async Task A_due_instant_with_an_offset_is_stored_as_the_same_utc_instant_and_sent_once_due(int offsetHours, int offsetMinutes)
    {
        await using var provider = BuildProvider();
        var instant = DateTimeOffset.FromUnixTimeSeconds(_time.GetUtcNow().AddMinutes(10).ToUnixTimeSeconds()); // whole seconds: the column keeps microseconds
        var due = instant.ToOffset(new TimeSpan(offsetHours, offsetMinutes, 0));
        due.Offset.Should().NotBe(TimeSpan.Zero); // Npgsql refuses a timestamptz parameter with an offset

        await ScheduleAsync(provider, Envelope("m-offset"), due);

        var row = await ReadAsync("m-offset");
        row.DueAt.Offset.Should().Be(TimeSpan.Zero);
        row.DueAt.Should().Be(instant);
        row.NextAttemptAt.Should().Be(instant);
        (await RelayAsync(provider)).Should().Be(0);
        _send.Sent.Should().BeEmpty();

        _time.Advance(TimeSpan.FromMinutes(10));
        (await RelayAsync(provider)).Should().Be(1);
        _send.Sent.Should().ContainSingle().Which.MessageId.Should().Be("m-offset");
        (await CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_due_row_is_sent_once_with_its_envelope_and_deleted()
    {
        await using var provider = BuildProvider();
        var occurred = _time.GetUtcNow().AddMinutes(-3);
        const string traceParent = "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-01";
        var headers = new Dictionary<string, string>
        {
            ["tenant"] = "acme",
            [MessageHeaderConstants.TraceParent] = traceParent,
            [MessageHeaderConstants.TargetEndpoint] = "svc-a",
        };
        var envelope = Envelope("m-full") with
        {
            Destination = "svc-a",
            OccurredOnUtc = occurred,
            ReplyTo = "replies",
            CorrelationId = "corr-1",
            ConversationId = "conv-1",
            CausationId = "cause-1",
            DeliveryCount = 3,
            PartitionKey = "tenant-9",
            Durable = true,
            Priority = 4,
            TimeToLive = TimeSpan.FromMinutes(7),
            Headers = headers,
        };
        await ScheduleAsync(provider, envelope, _time.GetUtcNow().AddSeconds(30));
        _time.Advance(TimeSpan.FromSeconds(31));

        (await RelayAsync(provider)).Should().Be(1);

        var sent = _send.Sent.Should().ContainSingle().Which;
        sent.MessageId.Should().Be("m-full");
        sent.Destination.Should().Be("svc-a");
        sent.Body.Should().BeEquivalentTo(new PingEvent { Value = "v" });
        sent.BodyType.Should().Be<PingEvent>();
        sent.ContentType.Should().Be("application/json");
        sent.OccurredOnUtc.Should().Be(occurred);
        sent.ReplyTo.Should().Be("replies");
        sent.CorrelationId.Should().Be("corr-1");
        sent.ConversationId.Should().Be("conv-1");
        sent.CausationId.Should().Be("cause-1");
        sent.DeliveryCount.Should().Be(3);
        sent.PartitionKey.Should().Be("tenant-9");
        sent.Durable.Should().BeTrue();
        sent.Priority.Should().Be(4);
        sent.TimeToLive.Should().Be(TimeSpan.FromMinutes(7));
        sent.Headers.Should().BeEquivalentTo(headers); // custom, reserved and traceparent headers all survive
        sent.NotBeforeUtc.Should().BeNull();
        sent.RawBody.Should().BeNull();
        (await CountAsync()).Should().Be(0);
        _logs.Entries.Should().ContainSingle(entry => entry.EventId == 6210 && entry.Level == LogLevel.Debug);

        (await RelayAsync(provider)).Should().Be(0); // the row is gone: nothing is sent twice
        _send.Sent.Should().HaveCount(1);
    }

    [Fact]
    public async Task The_send_continues_the_trace_the_row_was_scheduled_in()
    {
        const string traceId = "0af7651916cd43dd8448eb211c80319c";
        const string spanId = "b7ad6b7169203331";
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MessagingDiagnosticConstants.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
        };
        ActivitySource.AddActivityListener(listener);
        await using var provider = BuildProvider();
        var envelope = Envelope("m-trace") with { Headers = new Dictionary<string, string> { [MessageHeaderConstants.TraceParent] = $"00-{traceId}-{spanId}-01" } };
        await ScheduleAsync(provider, envelope, _time.GetUtcNow());

        (await RelayAsync(provider)).Should().Be(1);

        _send.Traces.Should().ContainSingle().Which.Should().Be((traceId, spanId)); // the send ran inside an activity of the producer's trace
    }

    [Fact]
    public async Task A_claim_checked_body_goes_back_on_the_wire_byte_for_byte()
    {
        await using var provider = BuildProvider();
        var serializer = provider.GetRequiredService<IMessageSerializer>();
        var wire = new PriceQuoted { OrderId = "o-1", Amount = 12.5m };
        byte[] bytes = serializer.Serialize(wire, typeof(PriceQuoted));
        var envelope = Envelope("m-claim") with { RawBody = bytes, RawBodyType = typeof(PriceQuoted) };
        await ScheduleAsync(provider, envelope, _time.GetUtcNow());

        (await RelayAsync(provider)).Should().Be(1);

        var sent = _send.Sent.Should().ContainSingle().Which;
        sent.RawBody.Should().NotBeNull();
        sent.RawBody!.Value.ToArray().Should().Equal(bytes);
        sent.RawBodyType.Should().Be<PriceQuoted>();
        sent.BodyType.Should().Be<PingEvent>(); // the logical type stays
        sent.ToWireBody(serializer).Should().Equal(bytes);
    }

    [Fact]
    public async Task A_transparently_transformed_body_with_no_wire_type_goes_back_on_the_wire_byte_for_byte()
    {
        await using var provider = BuildProvider();
        var serializer = provider.GetRequiredService<IMessageSerializer>();
        var compressed = Compress(serializer.Serialize(new PingEvent { Value = "v" }, typeof(PingEvent))); // what a compression step puts in RawBody: not readable by the serializer
        var envelope = Envelope("m-compressed") with { RawBody = compressed };
        await ScheduleAsync(provider, envelope, _time.GetUtcNow());

        (await RelayAsync(provider)).Should().Be(1);

        var sent = _send.Sent.Should().ContainSingle().Which;
        sent.RawBody.Should().NotBeNull();
        sent.RawBody!.Value.ToArray().Should().Equal(compressed);
        sent.RawBodyType.Should().BeNull(); // transparent: the bytes still decode as the body type
        sent.BodyType.Should().Be<PingEvent>();
        sent.ToWireBody(serializer).Should().Equal(compressed);
        (await CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_row_written_before_the_raw_body_flag_reads_a_wire_type_as_a_raw_body()
    {
        await using var provider = BuildProvider();
        var serializer = provider.GetRequiredService<IMessageSerializer>();
        byte[] bytes = serializer.Serialize(new PriceQuoted { OrderId = "o-1", Amount = 12.5m }, typeof(PriceQuoted));
        await ScheduleAsync(provider, Envelope("m-old-format") with { RawBody = bytes, RawBodyType = typeof(PriceQuoted) }, _time.GetUtcNow());
        await fixture.ExecuteAsync("UPDATE scheduled_messages SET envelope_json = (envelope_json::jsonb - 'rawBody')::text WHERE message_id = 'm-old-format'");

        (await RelayAsync(provider)).Should().Be(1);

        var sent = _send.Sent.Should().ContainSingle().Which;
        sent.RawBody!.Value.ToArray().Should().Equal(bytes);
        sent.RawBodyType.Should().Be<PriceQuoted>();
    }

    [Fact]
    public async Task Two_relays_send_every_due_row_once()
    {
        const int count = 60;
        const int batchSize = 7;
        await using var provider = BuildProvider(o => o.BatchSize = batchSize);
        var start = _time.GetUtcNow();
        for (var i = 0; i < count; i++)
            await ScheduleAsync(provider, Envelope($"m-{i:D3}"), start.AddMilliseconds(i));

        _time.Advance(TimeSpan.FromSeconds(5));

        // Drained once, 60 rows take count / batchSize passes; a relay that keeps re-sending a row it did not delete would never stop, so cap the sends and the time.
        const int maxSends = count + (2 * batchSize);
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _send.OnSend = () =>
        {
            if (_send.Attempted > maxSends)
                guard.Cancel();

            return Task.Delay(3); // widens the window in which an unlocked claim would be shared
        };

        await Task.WhenAll(Task.Run(() => RelayAsync(provider, guard.Token)), Task.Run(() => RelayAsync(provider, guard.Token)));

        guard.IsCancellationRequested.Should().BeFalse($"the relays must drain {count} due rows in about {(count / batchSize) + 1} batches and at most {maxSends} sends; a sent row that is not deleted, or a batch claimed twice, keeps them sending ({_send.Attempted} sends so far)");
        _send.Sent.Select(e => e.MessageId).Should().BeEquivalentTo(Enumerable.Range(0, count).Select(i => $"m-{i:D3}"));
        _send.Sent.Select(e => e.MessageId).Distinct().Should().HaveCount(count);
        (await CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_failed_send_backs_the_row_off_and_stops_the_batch()
    {
        await using var provider = BuildProvider();
        var start = _time.GetUtcNow();
        for (var i = 0; i < 3; i++)
            await ScheduleAsync(provider, Envelope($"m-{i}"), start.AddMilliseconds(i));

        _time.Advance(TimeSpan.FromSeconds(1));
        _send.Fail = true;

        (await RelayAsync(provider)).Should().Be(0);

        var first = await ReadAsync("m-0");
        first.Attempts.Should().Be(1);
        first.ParkedAt.Should().BeNull();
        first.Error.Should().Be("broker down");
        var backoff = first.NextAttemptAt - _time.GetUtcNow();
        backoff.Should().BeGreaterThan(TimeSpan.FromSeconds(2.4)); // half to all of the 5s base delay
        backoff.Should().BeLessThan(TimeSpan.FromSeconds(5.1));
        _send.Attempted.Should().Be(1); // the batch stopped at the first transport fault
        (await ReadAsync("m-1")).Attempts.Should().Be(0);
        (await ReadAsync("m-2")).Attempts.Should().Be(0);
        _logs.Entries.Should().ContainSingle(entry => entry.EventId == 6211 && entry.Level == LogLevel.Warning);

        // The backed-off row is not claimed again until it is due, so a short outage does not burn its attempts.
        await RelayAsync(provider);
        (await ReadAsync("m-0")).Attempts.Should().Be(1);

        _time.Advance(TimeSpan.FromSeconds(30));
        _send.Fail = false;
        (await RelayAsync(provider)).Should().Be(3);
        (await CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_type_backs_off_and_the_batch_goes_on()
    {
        await using var provider = BuildProvider();
        var start = _time.GetUtcNow();
        await ScheduleAsync(provider, Envelope("m-unknown"), start);
        await ScheduleAsync(provider, Envelope("m-good"), start.AddMilliseconds(1));
        await fixture.ExecuteAsync("UPDATE scheduled_messages SET type = 'no.such.Type' WHERE message_id = 'm-unknown'");
        _time.Advance(TimeSpan.FromSeconds(1));

        (await RelayAsync(provider)).Should().Be(1); // the unknown row is retried later; the row behind it is sent now

        var waiting = await ReadAsync("m-unknown");
        waiting.Attempts.Should().Be(1);
        waiting.ParkedAt.Should().BeNull();
        waiting.Error.Should().Contain("Unresolved event type 'no.such.Type'");
        waiting.NextAttemptAt.Should().BeAfter(_time.GetUtcNow());
        _send.Sent.Should().ContainSingle().Which.MessageId.Should().Be("m-good");
        _logs.Entries.Should().ContainSingle(entry => entry.EventId == 6212 && entry.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task A_row_an_old_replica_cannot_resolve_stays_until_a_replica_that_knows_the_type_sends_it()
    {
        await using var oldReplica = BuildProvider(knowsTypes: false);
        await using var newReplica = BuildProvider();
        await ScheduleAsync(newReplica, Envelope("m-rolling"), _time.GetUtcNow());
        _time.Advance(TimeSpan.FromSeconds(1));

        (await RelayAsync(oldReplica)).Should().Be(0);
        (await ReadAsync("m-rolling")).Attempts.Should().Be(1);
        _send.Sent.Should().BeEmpty();

        _time.Advance(TimeSpan.FromSeconds(30));
        (await RelayAsync(newReplica)).Should().Be(1);
        _send.Sent.Should().ContainSingle().Which.MessageId.Should().Be("m-rolling");
        (await CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task An_unknown_type_is_parked_at_the_cap_once_older_than_the_park_window()
    {
        await using var provider = BuildProvider(o => o.MaxRelayAttempts = 2);
        await ScheduleAsync(provider, Envelope("m-old"), _time.GetUtcNow().AddHours(-25)); // due 25 h ago: past the 24 h window
        await fixture.ExecuteAsync("UPDATE scheduled_messages SET type = 'no.such.Type'");

        await RelayAsync(provider);
        (await ReadAsync("m-old")).ParkedAt.Should().BeNull(); // one attempt of two
        _time.Advance(TimeSpan.FromSeconds(30));
        await RelayAsync(provider);

        var parked = await ReadAsync("m-old");
        parked.Attempts.Should().Be(2);
        parked.ParkedAt.Should().NotBeNull();
        parked.Error.Should().Contain("no.such.Type");
        _logs.Entries.Should().Contain(entry => entry.EventId == 6213 && entry.Level == LogLevel.Error);

        _time.Advance(TimeSpan.FromHours(1));
        (await RelayAsync(provider)).Should().Be(0); // parked rows are never claimed
        (await ReadAsync("m-old")).Attempts.Should().Be(2);
    }

    [Fact]
    public async Task A_row_at_the_cap_but_younger_than_the_park_window_keeps_retrying()
    {
        await using var provider = BuildProvider(o => o.MaxRelayAttempts = 2); // MinAgeBeforePark stays at its 24 h default
        await ScheduleAsync(provider, Envelope("m-young"), _time.GetUtcNow());
        _send.Fail = true;

        for (var pass = 0; pass < 4; pass++)
        {
            _time.Advance(TimeSpan.FromMinutes(20)); // past the 15 min backoff cap, so the row is due again
            await RelayAsync(provider);
        }

        var waiting = await ReadAsync("m-young");
        waiting.Attempts.Should().Be(4); // well past MaxRelayAttempts
        waiting.ParkedAt.Should().BeNull();
        waiting.Error.Should().Be("broker down");

        _send.Fail = false;
        _time.Advance(TimeSpan.FromMinutes(20));
        (await RelayAsync(provider)).Should().Be(1); // the outage ended inside the window: nothing was parked
    }

    [Theory]
    [InlineData("UPDATE scheduled_messages SET content_type = 'application/xml'", "application/xml")]
    [InlineData("UPDATE scheduled_messages SET envelope_json = '{not json'", "")]
    public async Task An_undecodable_row_is_parked_at_once(string corrupt, string errorContains)
    {
        await using var provider = BuildProvider();
        var start = _time.GetUtcNow();
        await ScheduleAsync(provider, Envelope("m-bad"), start);
        await ScheduleAsync(provider, Envelope("m-ok"), start.AddMilliseconds(1));
        await fixture.ExecuteAsync($"{corrupt} WHERE message_id = 'm-bad'");
        _time.Advance(TimeSpan.FromSeconds(1));

        (await RelayAsync(provider)).Should().Be(1); // the batch goes on past the poison row

        var parked = await ReadAsync("m-bad");
        parked.Attempts.Should().Be(1);
        parked.ParkedAt.Should().NotBeNull();
        parked.Error.Should().NotBeNullOrEmpty();
        if (errorContains.Length > 0)
            parked.Error.Should().Contain(errorContains);

        _send.Sent.Should().ContainSingle().Which.MessageId.Should().Be("m-ok");
        _logs.Entries.Should().ContainSingle(entry => entry.EventId == 6213 && entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task Relays_under_a_retrying_execution_strategy()
    {
        await using var provider = BuildProvider(retrying: true);
        await ScheduleAsync(provider, Envelope("m-1"), _time.GetUtcNow());
        await ScheduleAsync(provider, Envelope("m-2"), _time.GetUtcNow());

        (await RelayAsync(provider)).Should().Be(2);
    }

    [Fact]
    public async Task A_transient_fault_replays_the_unit_and_sends_again_under_the_same_id()
    {
        var fault = new TransientFaultInterceptor(sql => sql.StartsWith("DELETE", StringComparison.Ordinal) && sql.Contains("scheduled_messages", StringComparison.Ordinal));
        await using var provider = BuildProvider(retrying: true, interceptor: fault);
        await ScheduleAsync(provider, Envelope("m-replay"), _time.GetUtcNow());

        (await RelayAsync(provider)).Should().Be(1);

        fault.Fired.Should().Be(1);
        _send.Sent.Select(e => e.MessageId).Should().Equal("m-replay", "m-replay"); // the first send's delete was lost with the failed save: at-least-once, one id
        (await CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Registering_the_store_replaces_the_scheduler_and_adds_the_relay_job()
    {
        // The transport default is a TryAdd, so the explicit store wins in either call order.
        foreach (var storeFirst in new[] { true, false })
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddDbContext<OutboxInboxTestDbContext>(builder => builder.UseNpgsql(fixture.ConnectionString).UseSnakeCaseNamingConvention());
            if (storeFirst)
                services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(o => o.PollInterval = TimeSpan.FromMilliseconds(250));
            services.AddScannedHandlerDependencies();
            services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
            if (!storeFirst)
                services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(o => o.PollInterval = TimeSpan.FromMilliseconds(250));

            await using var provider = services.BuildServiceProvider();

            provider.GetRequiredService<IDelayedDeliveryService>().GetType().Name.Should().StartWith("EfScheduledDeliveryService");
            using var scope = provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<IScheduledMessageRelay>().Should().NotBeNull();
            provider.GetRequiredService<ScheduledDeliveryOptions>().PollInterval.Should().Be(TimeSpan.FromMilliseconds(250));
            provider.GetRequiredService<IOptionsMonitor<PeriodicJobOptions>>().Get("scheduled-delivery-relay:OutboxInboxTestDbContext")
                .Interval.Should().Be(TimeSpan.FromMilliseconds(250)); // the job polls at the store's interval
        }
    }

    [Fact]
    public void Registering_the_store_twice_for_one_context_is_idempotent()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<OutboxInboxTestDbContext>(builder => builder.UseNpgsql(fixture.ConnectionString));
        services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(o => o.BatchSize = 5);
        var registered = services.Count;

        var second = () => services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(o => o.BatchSize = 9); // the same job name would throw if it registered again

        second.Should().NotThrow();
        services.Count.Should().Be(registered);
        using var provider = services.BuildServiceProvider();
        provider.GetRequiredService<ScheduledDeliveryOptions>().BatchSize.Should().Be(5); // the first call's options win
    }

    [Fact]
    public async Task A_delayed_publish_on_the_in_memory_transport_with_the_store_is_handled_once_due()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScannedHandlerDependencies();
        builder.Services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        builder.Services.Replace(ServiceDescriptor.Singleton<TimeProvider>(_time));
        builder.Services.AddDbContext<OutboxInboxTestDbContext>(options => options.UseNpgsql(fixture.ConnectionString).UseSnakeCaseNamingConvention());
        builder.Services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(o => o.PollInterval = TimeSpan.FromDays(1)); // the test runs the relay pass itself
        using var host = builder.Build();
        await host.StartAsync();
        var collector = host.Services.GetRequiredService<EventCollector>();

        await host.Services.GetRequiredService<IEventBus>().PublishAsync(new PingEvent { Value = "in-memory-later" }, new PublishOptions { Delay = TimeSpan.FromMinutes(10) });

        (await CountAsync()).Should().Be(1); // the in-memory transport handed the delayed envelope to the store
        (await collector.WaitForCountAsync(1, TimeSpan.FromMilliseconds(300))).Should().BeFalse();

        _time.Advance(TimeSpan.FromMinutes(10));
        await using (var scope = host.Services.CreateAsyncScope())
            (await scope.ServiceProvider.GetRequiredService<IScheduledMessageRelay>().RelayDueAsync()).Should().Be(1);

        (await collector.WaitForCountAsync(1, TimeSpan.FromSeconds(10))).Should().BeTrue();
        (await collector.WaitForCountAsync(2, TimeSpan.FromMilliseconds(300))).Should().BeFalse(); // handled once
        (await CountAsync()).Should().Be(0);
        await host.StopAsync();
    }

    /// <summary>Builds a host over the store; <paramref name="knowsTypes"/> false is a replica of an older version that has no event type registered.</summary>
    private ServiceProvider BuildProvider(Action<ScheduledDeliveryOptions>? configure = null, bool retrying = false, bool knowsTypes = true, TransientFaultInterceptor? interceptor = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(logging => logging.SetMinimumLevel(LogLevel.Debug).AddProvider(_logs));
        services.AddScannedHandlerDependencies();
        if (knowsTypes)
            services.AddInMemoryEventBus(typeof(PingHandler).Assembly);
        else
            services.AddInMemoryReliability();
        services.Replace(ServiceDescriptor.Singleton<ISendTransport>(_send));
        services.Replace(ServiceDescriptor.Singleton<TimeProvider>(_time));
        services.AddDbContext<OutboxInboxTestDbContext>(
            builder => builder
                .UseNpgsql(fixture.ConnectionString, npgsql => { if (retrying) npgsql.EnableRetryOnFailure(3); })
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(interceptor is null ? [] : [interceptor]));
        services.AddEfScheduledDelivery<OutboxInboxTestDbContext>(configure);
        return services.BuildServiceProvider();
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(bytes);

        return output.ToArray();
    }

    private static EventEnvelopeModel Envelope(string messageId) => new()
    {
        MessageId = messageId,
        Body = new PingEvent { Value = "v" },
        BodyType = typeof(PingEvent),
    };

    private static ValueTask ScheduleAsync(ServiceProvider provider, EventEnvelopeModel envelope, DateTimeOffset notBeforeUtc)
        => provider.GetRequiredService<IDelayedDeliveryService>().ScheduleAsync(envelope with { NotBeforeUtc = notBeforeUtc }, notBeforeUtc, CancellationToken.None);

    private static async Task<int> RelayAsync(ServiceProvider provider, CancellationToken cancellationToken = default)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IScheduledMessageRelay>().RelayDueAsync(cancellationToken);
    }

    private async Task<int> CountAsync()
    {
        await using var context = fixture.NewContext();
        return await context.Set<ScheduledMessageEntity>().CountAsync();
    }

    private async Task<ScheduledMessageEntity> ReadAsync(string messageId)
    {
        await using var context = fixture.NewContext();
        return await context.Set<ScheduledMessageEntity>().AsNoTracking().SingleAsync(row => row.MessageId == messageId);
    }
}
