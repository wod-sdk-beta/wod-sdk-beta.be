using Microsoft.AspNetCore.Builder;

namespace WoD.Sdk.Beta.Be.Web.Compression;

/// <summary>Provides the endpoint conventions the response compression provider reads.</summary>
public static class ResponseCompressionEndpointExtensions
{
    /// <summary>Sends this endpoint's responses uncompressed, for a body that carries a secret next to input the caller shapes (BREACH).</summary>
    /// <param name="builder">The endpoint or group to mark.</param>
    public static TBuilder WithoutResponseCompression<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.WithMetadata(new SkipResponseCompressionMetadata());
    }
}
