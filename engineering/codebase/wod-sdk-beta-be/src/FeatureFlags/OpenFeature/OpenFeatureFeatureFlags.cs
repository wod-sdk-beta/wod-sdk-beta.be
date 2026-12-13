using OpenFeature;
using WoD.Sdk.Beta.Be.FeatureFlags.Core;

namespace WoD.Sdk.Beta.Be.FeatureFlags.OpenFeature;

/// <summary>
/// <see cref="IFeatureFlags"/> over an OpenFeature <see cref="IFeatureClient"/> — a flag is on when the provider's
/// boolean evaluation says so. A flag the provider does not know, or an evaluation that errors, reads as off (OpenFeature
/// answers the default value, here <see langword="false"/>), matching a missing flag in Microsoft.FeatureManagement.
/// </summary>
public sealed class OpenFeatureFeatureFlags : IFeatureFlags
{
    private readonly IFeatureClient _client;

    /// <summary>Creates the adapter over an OpenFeature client.</summary>
    /// <param name="client">The OpenFeature client whose provider holds the flags.</param>
    public OpenFeatureFeatureFlags(IFeatureClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        _client = client;
    }

    /// <inheritdoc />
    public async ValueTask<bool> IsEnabledAsync(string feature, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(feature);
        cancellationToken.ThrowIfCancellationRequested();
        return await _client.GetBooleanValueAsync(feature, false, cancellationToken: cancellationToken);
    }
}
