using System.IO.Compression;
using System.Net;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using WoD.Sdk.Beta.Be.Web.Hosting;
using WoD.Sdk.Beta.Be.Web.RequestLimits;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.RequestLimits;

/// <summary>The request body limit bounds the decompressed body too, so a small compressed body cannot inflate past it (a decompression bomb).</summary>
public sealed class RequestDecompressionLimitTests
{
    private const int Limit = 1024 * 1024;

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task Decompression_ShouldAdmitABody_WhenItInflatesWithinTheLimit(string encoding)
    {
        await using var app = await StartAsync();
        using var request = CompressedRequest(encoding, Limit / 2);

        using var response = await Client(app).SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be((Limit / 2).ToString());
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData("deflate")]
    [InlineData("br")]
    public async Task Decompression_ShouldRefuseABody_WhenItInflatesPastTheLimit(string encoding)
    {
        await using var app = await StartAsync();
        using var request = CompressedRequest(encoding, Limit * 10);
        (await request.Content!.ReadAsByteArrayAsync()).Length.Should().BeLessThan(Limit); // only the decompressed bound can refuse this body

        using var response = await Client(app).SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
    }

    private static HttpClient Client(WebApplication app) =>
        new() { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()) };

    private static HttpRequestMessage CompressedRequest(string encoding, int inflatedBytes)
    {
        using var compressed = new MemoryStream();
        using (Stream encoder = encoding switch
        {
            "gzip" => new GZipStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true),
            "deflate" => new ZLibStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true),
            _ => new BrotliStream(compressed, CompressionLevel.SmallestSize, leaveOpen: true),
        })
        {
            encoder.Write(new byte[inflatedBytes]);
        }

        var content = new ByteArrayContent(compressed.ToArray());
        content.Headers.ContentEncoding.Add(encoding);
        return new HttpRequestMessage(HttpMethod.Post, "/echo") { Content = content };
    }

    private static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        builder.Services.AddProxyAwareHosting();
        builder.Services.AddRequestLimits(options => options.MaxRequestBodySizeBytes = Limit); // after the hosting call, so this value wins
        var app = builder.Build();
        app.UseProxyAwareHosting();
        app.MapPost("/echo", async (HttpContext context) =>
        {
            long total = 0;
            var buffer = new byte[81920];
            int read;
            while ((read = await context.Request.Body.ReadAsync(buffer)) > 0)
                total += read;
            return Results.Text(total.ToString());
        });
        await app.StartAsync();
        return app;
    }
}
