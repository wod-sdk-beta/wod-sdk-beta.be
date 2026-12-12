using Microsoft.AspNetCore.Http;

namespace WoD.Sdk.Beta.Be.Messaging.Webhooks.Inbound.Validators;

/// <summary>Validates this SDK's outbound signature, so one product can receive another's webhooks.</summary>
/// <remarks>
/// <c>X-Webhook-Signature: sha256=&lt;hex&gt;</c> over <c>{X-Webhook-Id}.{X-Webhook-Timestamp}.{body}</c>, so the id the dedupe keys on
/// is signed; an id holding <c>.</c> is refused, so the signed string splits one way only. The event travels in its own header.
/// </remarks>
public sealed class WodWebhookSignatureValidator : IWebhookSignatureValidator
{
    private const string Prefix = WebhookSignatureHasher.Sha256Scheme + "=";

    /// <inheritdoc />
    public WebhookSignatureResult Validate(IHeaderDictionary headers, ReadOnlySpan<byte> body, WebhookReceiverOptions receiver, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(receiver);
        string? signature = headers[WebhookHeaderConstants.Signature];
        string? timestamp = headers[WebhookHeaderConstants.Timestamp];
        string? id = headers[WebhookHeaderConstants.Id];
        if (string.IsNullOrEmpty(signature) || string.IsNullOrEmpty(timestamp) || string.IsNullOrEmpty(id))
            return WebhookSignatureResult.Failed(WebhookSignatureFailure.Missing);
        if (!signature.StartsWith(Prefix, StringComparison.Ordinal) || !timestamp.TryReadUnixSeconds(out var signedAt) || id.Contains('.', StringComparison.Ordinal))
            return WebhookSignatureResult.Failed(WebhookSignatureFailure.Malformed);

        var content = body.Around($"{id}.{timestamp}.");
        if (!receiver.Secrets.Any(secret => secret.Utf8().HmacSha256(content).MatchesHex(signature[Prefix.Length..])))
            return WebhookSignatureResult.Failed(WebhookSignatureFailure.Mismatch);
        if (!signedAt.IsWithin(now, receiver.Tolerance))
            return WebhookSignatureResult.Failed(WebhookSignatureFailure.Stale);

        return new WebhookSignatureResult
        {
            DeliveryId = id,
            EventType = headers[WebhookHeaderConstants.Event],
            Timestamp = signedAt,
        };
    }
}
