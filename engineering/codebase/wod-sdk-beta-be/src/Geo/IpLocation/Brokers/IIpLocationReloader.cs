namespace WoD.Sdk.Beta.Be.Geo.IpLocation.Brokers;

/// <summary>Defines telling an IP location reader that its database file was replaced.</summary>
/// <remarks>The download service calls it right after the new file is in place; it is not a request-path call.</remarks>
public interface IIpLocationReloader
{
    /// <summary>Reads the database file now and swaps the new reader in; lookups keep the previous reader until the swap.</summary>
    /// <remarks>
    ///   - runs on the caller's thread and may take as long as reading the whole file
    ///   - a missing, corrupt or unreadable file is logged and the previous database stays active; it does not throw for data faults
    /// </remarks>
    void Reload();
}
