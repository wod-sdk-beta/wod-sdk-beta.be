using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace WoD.Sdk.Beta.Be.Web.Compression;

/// <summary>
/// Compresses what the framework's provider would, except a response marked <c>Cache-Control: no-store</c> — a token or
/// another secret not meant to be kept — and an endpoint marked <see cref="SkipResponseCompressionMetadata"/>, so the
/// size of the encoded body cannot leak the secret to a caller who shapes the request (BREACH).
/// <para>
/// The framework asks at the first write of the body, before the <c>Response.OnStarting</c> callbacks run, so the
/// <c>no-store</c> mark must already be on the response by then: set it in middleware ahead of <c>next</c>, with
/// <c>[ResponseCache(NoStore = true)]</c>, or in the endpoint before it writes. A value set in <c>OnStarting</c> comes too
/// late and the body is still compressed; mark such an endpoint <c>.WithoutResponseCompression()</c> instead.
/// </para>
/// </summary>
/// <param name="services">The service provider the framework's provider resolves its compression providers from.</param>
/// <param name="options">The response compression options.</param>
internal sealed class NoStoreAwareResponseCompressionProvider(IServiceProvider services, IOptions<ResponseCompressionOptions> options)
    : ResponseCompressionProvider(services, options)
{
    private const string NoStore = "no-store";

    /// <inheritdoc />
    public override bool ShouldCompressResponse(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.GetEndpoint()?.Metadata.GetMetadata<SkipResponseCompressionMetadata>() is not null)
            return false;

        return !SaysNoStore(context.Response.Headers[HeaderNames.CacheControl]) && base.ShouldCompressResponse(context);
    }

    /// <summary>Reads the directives of every <c>Cache-Control</c> line, ignoring case and arguments.</summary>
    private static bool SaysNoStore(Microsoft.Extensions.Primitives.StringValues cacheControl)
    {
        foreach (var line in cacheControl)
        {
            foreach (var directive in (line ?? "").Split(','))
            {
                var name = directive.AsSpan().Trim();
                var argument = name.IndexOf('=');
                if (argument >= 0)
                    name = name[..argument].TrimEnd();
                if (name.Equals(NoStore, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }
}
