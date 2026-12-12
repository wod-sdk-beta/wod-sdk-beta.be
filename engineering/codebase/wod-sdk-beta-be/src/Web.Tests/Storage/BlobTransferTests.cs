using System.Net;
using System.Net.Http.Headers;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using WoD.Sdk.Beta.Be.Meta;
using WoD.Sdk.Beta.Be.Storage.Core;
using WoD.Sdk.Beta.Be.Storage.FileSystem;
using WoD.Sdk.Beta.Be.Storage.Transfer;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Storage;

/// <summary>HMAC-signed transfer URLs over local storage: direct upload and download, and every way a URL is refused.</summary>
public sealed class BlobTransferTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wod-transfer-" + Guid.NewGuid().ToString("N"));
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 9, 28, 9, 0, 0, TimeSpan.Zero));
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.AddApiDefaults(options =>
        {
            options.EnableHttpsRedirection = false;
            options.EnableOtlpExporters = false;
            options.ExposeOpenApi = false;
            options.EnableRateLimiting = false;
        });
        builder.Services.AddSingleton<TimeProvider>(_time);
        builder.Services.AddLocalBlobStorage(_root);
        builder.Services.AddBlobTransferUrls(o =>
        {
            o.BaseUrl = new Uri("http://localhost/files");
            o.SigningKey = "0123456789abcdef0123456789abcdef";
            o.MaxUploadBytes = 1024;
            o.InlineContentTypes.Add("image/png");
        });
        _app = builder.Build();
        _app.UseApiDefaults();
        _app.MapBlobTransferEndpoints();
        await _app.StartAsync();
        _client = _app.GetTestServer().CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task SignedUrls_ShouldUploadAndDownloadDirectly()
    {
        var urls = _app.Services.GetRequiredService<IBlobUrlIssuer>();
        var upload = await urls.IssueWriteUrlAsync("reports/q3 summary.pdf", TimeSpan.FromMinutes(10), "application/pdf");
        upload.Method.Should().Be("PUT");
        upload.Headers.Should().ContainKey("Content-Type").WhoseValue.Should().Be("application/pdf");

        (await SendAsync(HttpMethod.Put, upload.Url, "%PDF-1.7 body"u8.ToArray(), "application/pdf")).StatusCode.Should().Be(HttpStatusCode.OK);

        var download = await urls.IssueReadUrlAsync("reports/q3 summary.pdf", TimeSpan.FromMinutes(10), "Q3 отчёт.pdf");
        using var response = await _client.GetAsync(download.Url);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be("%PDF-1.7 body");
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/pdf");
        response.Content.Headers.ContentDisposition!.FileNameStar.Should().Be("Q3 отчёт.pdf");
    }

    [Fact]
    public async Task AlteredExpiredOrMismatchedRequests_ShouldBeRefused()
    {
        var urls = _app.Services.GetRequiredService<IBlobUrlIssuer>();
        var upload = await urls.IssueWriteUrlAsync("a/b.png", TimeSpan.FromMinutes(1), "image/png");

        (await SendAsync(HttpMethod.Put, upload.Url, [1, 2, 3], "image/jpeg")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "another media type");
        (await SendAsync(HttpMethod.Put, new Uri(upload.Url.ToString().Replace("a/b.png", "a/c.png", StringComparison.Ordinal)), [1], "image/png"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "another path");
        (await SendAsync(HttpMethod.Put, upload.Url, new byte[2048], "image/png")).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);

        (await SendAsync(HttpMethod.Put, upload.Url, [1, 2, 3], "image/png")).StatusCode.Should().Be(HttpStatusCode.OK);
        var download = await urls.IssueReadUrlAsync("a/b.png", TimeSpan.FromMinutes(1));
        (await _client.GetAsync(new Uri(download.Url + "x"))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "an altered signature");
        (await _client.PutAsync(download.Url, new ByteArrayContent([9]))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a read URL cannot write");

        _time.Advance(TimeSpan.FromMinutes(2));
        (await _client.GetAsync(download.Url)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the URL expired");
        await FluentActions.Awaiting(() => urls.IssueReadUrlAsync("a/b.png", TimeSpan.FromDays(8))).Should().ThrowAsync<ArgumentOutOfRangeException>();
        await FluentActions.Awaiting(() => urls.IssueReadUrlAsync("../etc/passwd", TimeSpan.FromMinutes(1))).Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task OversizedChunkedUpload_ShouldAnswer413AndKeepTheStoredBlob()
    {
        var urls = _app.Services.GetRequiredService<IBlobUrlIssuer>();
        var upload = await urls.IssueWriteUrlAsync("docs/keep.bin", TimeSpan.FromMinutes(1));
        (await SendAsync(HttpMethod.Put, upload.Url, "first version"u8.ToArray(), "application/octet-stream")).StatusCode.Should().Be(HttpStatusCode.OK);

        using var oversized = new HttpRequestMessage(HttpMethod.Put, upload.Url) { Content = new StreamContent(new UnsizedStream(new byte[4096])) };
        oversized.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        using var refused = await _client.SendAsync(oversized);

        refused.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        var download = await urls.IssueReadUrlAsync("docs/keep.bin", TimeSpan.FromMinutes(1));
        using var kept = await _client.GetAsync(download.Url);
        kept.StatusCode.Should().Be(HttpStatusCode.OK);
        (await kept.Content.ReadAsStringAsync()).Should().Be("first version");
    }

    [Fact]
    public async Task UserContentWithoutAName_ShouldDownloadAsAnAttachmentUnlessItsTypeIsListedInline()
    {
        var urls = _app.Services.GetRequiredService<IBlobUrlIssuer>();
        foreach (var (path, type) in new[] { ("up/page.html", "text/html"), ("up/image.svg", "image/svg+xml"), ("up/photo.png", "image/png") })
        {
            var upload = await urls.IssueWriteUrlAsync(path, TimeSpan.FromMinutes(1), type);
            (await SendAsync(HttpMethod.Put, upload.Url, "<script>alert(1)</script>"u8.ToArray(), type)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        foreach (var path in new[] { "up/page.html", "up/image.svg" })
        {
            using var response = await _client.GetAsync((await urls.IssueReadUrlAsync(path, TimeSpan.FromMinutes(1))).Url);
            response.Content.Headers.ContentDisposition!.DispositionType.Should().Be("attachment", path);
            response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
            response.Headers.GetValues("Content-Security-Policy").Should().ContainSingle().Which.Should().Contain("sandbox");
        }

        using var inline = await _client.GetAsync((await urls.IssueReadUrlAsync("up/photo.png", TimeSpan.FromMinutes(1))).Url);
        inline.Content.Headers.ContentDisposition.Should().BeNull("a listed type renders inline");
        inline.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
    }

    [Fact]
    public async Task ActiveContentTypeListedInline_ShouldFailOptionsValidation()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Services.AddBlobTransferUrls(o =>
        {
            o.BaseUrl = new Uri("http://localhost/files");
            o.SigningKey = "0123456789abcdef0123456789abcdef";
            o.InlineContentTypes.Add("image/svg+xml");
        });
        await using var app = builder.Build();

        FluentActions.Invoking(() => app.Services.GetRequiredService<IOptions<BlobTransferOptions>>().Value)
            .Should().Throw<OptionsValidationException>().WithMessage("*InlineContentTypes*");
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, byte[] body, string contentType)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var request = new HttpRequestMessage(method, url) { Content = content };
        return await _client.SendAsync(request);
    }

    /// <summary>A body whose length is unknown, so the request goes out chunked and only the stream cap can stop it.</summary>
    private sealed class UnsizedStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }
    }
}
