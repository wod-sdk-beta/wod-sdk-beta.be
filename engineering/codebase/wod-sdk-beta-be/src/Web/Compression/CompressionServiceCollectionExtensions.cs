using System.IO.Compression;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace WoD.Sdk.Beta.Be.Web.Compression;

/// <summary>Provides Brotli and Gzip response compression at <c>Fastest</c> level.</summary>
public static class CompressionServiceCollectionExtensions
{
    /// <summary>Registers response compression. Pair with <c>app.UseResponseCompression()</c>.</summary>
    /// <remarks>A response that says <c>Cache-Control: no-store</c> and an endpoint marked <c>WithoutResponseCompression()</c> go out uncompressed.</remarks>
    /// <param name="services">The service collection to configure.</param>
    public static IServiceCollection AddBrotliGzipCompression(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            // Static files type scripts as text/javascript, and rendered images may be SVG; neither is a framework default.
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes
                .Concat(["text/javascript", "image/svg+xml", "application/manifest+json"])
                .Distinct(StringComparer.OrdinalIgnoreCase);
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
        });

        // The framework registers its own provider with TryAdd; the no-store aware one takes its place.
        services.Replace(ServiceDescriptor.Singleton<IResponseCompressionProvider, NoStoreAwareResponseCompressionProvider>());

        services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
        services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);

        return services;
    }
}
