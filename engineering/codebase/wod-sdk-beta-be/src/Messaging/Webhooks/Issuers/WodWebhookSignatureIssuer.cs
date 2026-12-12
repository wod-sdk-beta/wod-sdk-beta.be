using System.Globalization;

namespace WoD.Sdk.Beta.Be.Messaging.Webhooks.Issuers;

/// <summary>Issues this SDK's signature headers: <c>X-Webhook-Signature</c> over <c>{id}.{timestamp}.{body}</c> from the registered hasher, plus the timestamp and id.</summary>
/// <param name="hasher">Computes the <c>sha256=</c> signature.</param>
public sealed class WodWebhookSignatureIssuer(IWebhookSignatureHasher hasher) : IWebhookSignatureIssuer
{
    /// <inheritdoc />
    public string Scheme => WebhookSchemeNameConstants.Wod;

    /// <inheritdoc />
    public IReadOnlyDictionary<string, string> Issue(WebhookSigningModel signing)
    {
        ArgumentNullException.ThrowIfNull(signing);
        var timestamp = signing.Timestamp.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [WebhookHeaderConstants.Signature] = hasher.Create(signing.Secret, signing.DeliveryId, timestamp, signing.Payload.Span),
            [WebhookHeaderConstants.Timestamp] = timestamp,
            [WebhookHeaderConstants.Id] = signing.DeliveryId,
        };
    }
}
