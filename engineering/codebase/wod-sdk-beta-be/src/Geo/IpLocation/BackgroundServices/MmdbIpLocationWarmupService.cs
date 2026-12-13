using Microsoft.Extensions.Hosting;
using WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;

namespace WoD.Sdk.Beta.Be.Geo.IpLocation.BackgroundServices;

/// <summary>Makes sure the IP location database is read when the host starts, so the first request never pays for the file read.</summary>
/// <remarks>
///   - resolving this service builds the broker, which reads the file; <see cref="StartAsync"/> then tops that up if the file appeared in between
///   - a missing file is the broker's usual warning and not a failure: the host starts and the background check loads the file when it appears
/// </remarks>
internal sealed class MmdbIpLocationWarmupService : IHostedService
{
    private readonly MmdbIpLocationBroker _broker;

    /// <summary>Creates the warm-up over the broker the host serves lookups from.</summary>
    /// <param name="broker">The broker to warm.</param>
    public MmdbIpLocationWarmupService(MmdbIpLocationBroker broker)
    {
        ArgumentNullException.ThrowIfNull(broker);
        _broker = broker;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _broker.Warm();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
