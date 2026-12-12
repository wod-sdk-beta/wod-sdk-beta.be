using AwesomeAssertions;
using WoD.Sdk.Beta.Be.Messaging.Transport;

namespace WoD.Sdk.Beta.Be.Messaging.Tests;

/// <summary>The wire rule that lets a re-sent message keep the count of the deliveries before it, on every broker.</summary>
public sealed class DeliveryCountHeaderTests
{
    [Fact]
    public void Combine_WithoutHeader_ReturnsNative()
    {
        DeliveryCountHeader.Combine(native: 1, header: null).Should().Be(1);
        DeliveryCountHeader.Combine(native: 2, header: null).Should().Be(2);
    }

    [Fact]
    public void Combine_AddsNativeRedeliveriesToTheHeader()
    {
        DeliveryCountHeader.Combine(native: 2, header: "3").Should().Be(4); // three deliveries before this copy, one redelivery of it
        DeliveryCountHeader.Combine(native: 1, header: "3").Should().Be(3); // first delivery of the copy: the header alone
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("0")]
    [InlineData("-4")]
    [InlineData("2.5")]
    public void Combine_IgnoresAMalformedOrNonPositiveHeader(string header)
        => DeliveryCountHeader.Combine(native: 2, header).Should().Be(2);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Format_ReturnsNullForAFreshPublish(int deliveryCount)
        => DeliveryCountHeader.Format(deliveryCount).Should().BeNull();

    [Fact]
    public void Format_WritesAPositiveCountInvariantly()
        => DeliveryCountHeader.Format(3).Should().Be("3");
}
