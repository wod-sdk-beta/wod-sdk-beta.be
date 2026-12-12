using System.Globalization;

namespace WoD.Sdk.Beta.Be.Messaging.Transport;

/// <summary>Carries EventEnvelopeModel.DeliveryCount across a re-send, so a copy keeps the count of the deliveries before it.</summary>
/// <remarks>
///   - the header counts the deliveries before this copy existed
///   - the native counter of a broker counts this copy's own redeliveries
///   - a transport's own redelivery limit keeps reading the native count
/// </remarks>
internal static class DeliveryCountHeader
{
    /// <summary>The header value for <paramref name="deliveryCount"/>; null when it is not positive (a fresh publish carries none).</summary>
    /// <param name="deliveryCount">The envelope's delivery count.</param>
    public static string? Format(int deliveryCount)
        => deliveryCount > 0 ? deliveryCount.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>The received count: <c>header + (native - 1)</c> when the header parses to a positive int, else <paramref name="native"/>.</summary>
    /// <param name="native">The broker's own count of this copy's deliveries, starting at 1.</param>
    /// <param name="header">The <c>wod-delivery-count</c> header value, or null.</param>
    public static int Combine(int native, string? header)
    {
        // A malformed or non-positive value counts as no header, so a bad header cannot dead-letter on arrival.
        if (!int.TryParse(header, NumberStyles.Integer, CultureInfo.InvariantCulture, out var carried) || carried <= 0)
            return native;

        var redeliveries = Math.Max(native - 1, 0);
        return carried > int.MaxValue - redeliveries ? int.MaxValue : carried + redeliveries;
    }
}
