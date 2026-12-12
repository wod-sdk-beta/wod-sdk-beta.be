using System.Globalization;
using System.Text.Json;
using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Messaging.Models;
using WoD.Sdk.Beta.Be.Messaging.Reliability.Ef;
using WoD.Sdk.Beta.Be.Messaging.Serialization;
using WoD.Sdk.Beta.Be.Messaging.Serialization.Serializers;
using WoD.Sdk.Beta.Be.Messaging.Transport;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// The CloudEvents <c>id</c> and <c>time</c> are the envelope's, fixed once when it was created: a re-serialization of
/// the same logical event (a retry, a restage) keeps the pair a consumer deduplicates on.
/// </summary>
public sealed class CloudEventsEnvelopeIdentityTests
{
    private static readonly DateTimeOffset Created = new(2026, 3, 4, 5, 6, 7, TimeSpan.Zero);

    [Fact]
    public void ToWireBody_ShouldReuseTheEnvelopeIdAndTime_OnEverySerialization()
    {
        var clock = new SteppingClock(Created.AddHours(1));
        var serializer = CloudEvents(clock);
        var envelope = Envelope("evt-1", Created);

        var first = envelope.ToWireBody(serializer);
        var second = envelope.ToWireBody(serializer);

        second.Should().Equal(first, "the same envelope is the same event");
        var (id, time) = IdentityOf(first);
        id.Should().Be("evt-1");
        time.Should().Be(Created);
    }

    [Fact]
    public void ToWireBody_ShouldKeepTheIdentity_WhenTheEnvelopeIsCopiedForARetry()
    {
        var serializer = CloudEvents(new SteppingClock(Created.AddDays(1)));
        var envelope = Envelope("evt-2", Created);

        var retried = (envelope with { DeliveryCount = 3, NotBeforeUtc = Created.AddMinutes(5) }).ToWireBody(serializer);

        IdentityOf(retried).Should().Be(("evt-2", Created));
    }

    [Fact]
    public void ToWireBody_ShouldLetAnIdFactoryWin_ForABusinessKey()
    {
        var serializer = CloudEvents(new SteppingClock(Created), new CloudEventsSerializerOptions { IdFactory = (_, _) => "order-9" });

        IdentityOf(Envelope("evt-3", Created).ToWireBody(serializer)).Id.Should().Be("order-9");
    }

    [Fact]
    public void ToWireBody_ShouldStillSerializeForOtherFormats_WithTheSameBody()
    {
        var envelope = Envelope("evt-4", Created);

        envelope.ToWireBody(new SystemTextJsonMessageSerializer()).Should().Equal(new SystemTextJsonMessageSerializer().Serialize(envelope.Body, envelope.BodyType));
    }

    [Fact]
    public void OutboxRestage_ShouldCarryTheStagedTimeIntoThePublishOptions()
    {
        var options = OutboxDispatchHeaderMapper.ToPublishOptions(new Dictionary<string, string>(), Guid.NewGuid(), Created);

        options.OccurredOnUtc.Should().Be(Created);
    }

    [Fact]
    public async Task Publish_ShouldFixTheEnvelopeTimeOnce_FromTheOptionsOrTheBusClock()
    {
        await using var harness = await MessagingTestHarness.StartAsync(services => services.AddScannedHandlerDependencies(), handlerAssemblies: [typeof(HarnessHandler).Assembly]);

        await harness.Bus.PublishAsync(new HarnessEvent { Tag = "restaged" }, new PublishOptions { MessageId = "row-1", OccurredOnUtc = Created });
        await harness.Bus.PublishAsync(new HarnessEvent { Tag = "fresh" });

        var restaged = harness.Published.Of<HarnessEvent>().Single(p => ((HarnessEvent)p.Body).Tag == "restaged").Envelope;
        var fresh = harness.Published.Of<HarnessEvent>().Single(p => ((HarnessEvent)p.Body).Tag == "fresh").Envelope;
        restaged.OccurredOnUtc.Should().Be(Created);
        fresh.OccurredOnUtc.Should().BeAfter(Created);
        (fresh with { DeliveryCount = 1 }).OccurredOnUtc.Should().Be(fresh.OccurredOnUtc, "a copy keeps the time it was created with");
    }

    private static EventEnvelopeModel Envelope(string id, DateTimeOffset occurred) => new()
    {
        MessageId = id,
        Body = new HarnessEvent { Tag = "x" },
        BodyType = typeof(HarnessEvent),
        OccurredOnUtc = occurred,
    };

    private static CloudEventsMessageSerializer CloudEvents(TimeProvider clock, CloudEventsSerializerOptions? options = null)
    {
        var registry = new MessageTypeRegistry();
        registry.Register(typeof(HarnessEvent));
        options ??= new CloudEventsSerializerOptions();
        options.Clock = clock;
        return new CloudEventsMessageSerializer(new MessageTypeMapper(registry), options);
    }

    private static (string Id, DateTimeOffset Time) IdentityOf(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        return (root.GetProperty("id").GetString()!, DateTimeOffset.Parse(root.GetProperty("time").GetString()!, CultureInfo.InvariantCulture));
    }

    /// <summary>A clock that moves on every read, so a serializer that stamps its own time shows.</summary>
    private sealed class SteppingClock(DateTimeOffset start) : TimeProvider
    {
        private int _reads;

        public override DateTimeOffset GetUtcNow() => start.AddSeconds(_reads++);
    }
}
