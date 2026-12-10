using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testcontainers.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.RabbitMq;
using WoD.Sdk.Beta.Be.Messaging.Reliability;
using WoD.Sdk.Beta.Be.Messaging.Saga;
using WoD.Sdk.Beta.Be.Messaging.Transport;
using WoD.Sdk.Beta.Be.Testing.Messaging;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>
/// The ownership predicate the fix turns on, asserted directly — no broker, so it runs in microseconds and names the
/// bug shape even if the container suite is skipped.
/// </summary>
public sealed class MessageHeaderOwnershipTests
{
    private static readonly AdapterOwnedHeaderContract Contract = new();
    [Fact]
    public void Adapter_owned_is_strictly_narrower_than_reserved()
    {
        // The bug in one line: adapters strip the whole wod- namespace but re-stamp only the adapter-owned subset.
        MessageHeaderConstants.IsReserved(SecondLevelRetryHeaderConstants.Tier).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(SecondLevelRetryHeaderConstants.Tier).Should().BeFalse();
        MessageHeaderConstants.IsReserved(DeadLetterHeaderConstants.RedriveCount).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(DeadLetterHeaderConstants.RedriveCount).Should().BeFalse();
    }

    [Fact]
    public void Adapter_owned_is_exactly_the_set_each_adapter_re_derives_from_the_envelope()
    {
        // Pinned as a set: the predicate is only safe while it matches what the send path re-stamps.
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.EventType).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.ContentType).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.MessageId).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.PartitionKey).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.ReplyTo).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.CorrelationId).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.ConversationId).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.DeliveryCount).Should().BeTrue();

        // Death info is stamped only on a DLQ re-produce, so it is reserved-but-not-owned and rides through.
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.DeadLetterReason).Should().BeFalse();
        MessageHeaderConstants.IsAdapterOwned(MessageHeaderConstants.DeadLetterExceptionType).Should().BeFalse();

        // W3C trace context is a standard name, not an SDK-owned one — never in the reserved namespace at all.
        MessageHeaderConstants.IsReserved(MessageHeaderConstants.TraceParent).Should().BeFalse();
    }

    [Fact]
    public void Feature_headers_compose_from_the_reserved_prefix_without_changing_their_wire_value()
    {
        // These literals pin the WIRE values — a changed string here is a timeout silently dropped mid-deploy.
        SagaHeaderConstants.TimeoutName.Should().Be("wod-saga-timeout-name");
        SagaHeaderConstants.TimeoutToken.Should().Be("wod-saga-timeout-token");

        // Both reserved, so propagation blocks them, and neither adapter-owned, so both ride a re-publish.
        MessageHeaderConstants.IsReserved(SagaHeaderConstants.TimeoutName).Should().BeTrue();
        MessageHeaderConstants.IsReserved(SagaHeaderConstants.TimeoutToken).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(SagaHeaderConstants.TimeoutName).Should().BeFalse();
        MessageHeaderConstants.IsAdapterOwned(SagaHeaderConstants.TimeoutToken).Should().BeFalse();

        // The claim-check reference must survive a retry / delay / redrive hop or the rehydrator finds nothing.
        ClaimCheckHeaderConstants.Reference.Should().Be("wod-claim-check");
        MessageHeaderConstants.IsReserved(ClaimCheckHeaderConstants.Reference).Should().BeTrue();
        MessageHeaderConstants.IsAdapterOwned(ClaimCheckHeaderConstants.Reference).Should().BeFalse();
    }
}
