namespace WoD.Sdk.Beta.Be.Web.RequestLimits;

/// <summary>Holds server request-size and header-timing limits that bound the compressed and the decompressed request body (a decompression-bomb vector), header size and slow headers.</summary>
public sealed record RequestLimitsOptions
{
    /// <summary>Max request body size in bytes; caps the compressed input and the decompressed body a decompression handler produces. Default 30 MB. <c>null</c> = no limit (not recommended).</summary>
    public long? MaxRequestBodySizeBytes { get; set; } = 30L * 1024 * 1024;

    /// <summary>Max total size of all request headers in bytes. Default 32 KB.</summary>
    public int MaxRequestHeadersTotalSizeBytes { get; set; } = 32 * 1024;

    /// <summary>Max size of the request line (method + URL + version) in bytes. Default 8 KB.</summary>
    public int MaxRequestLineSizeBytes { get; set; } = 8 * 1024;

    /// <summary>Time the server waits for the complete request headers before aborting the connection (slow-loris guard). Default 30s.</summary>
    public TimeSpan RequestHeadersTimeout { get; set; } = TimeSpan.FromSeconds(30);
}
