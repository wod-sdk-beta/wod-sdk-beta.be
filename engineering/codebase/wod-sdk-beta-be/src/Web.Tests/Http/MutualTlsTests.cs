using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using AwesomeAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using WoD.Sdk.Beta.Be.Http.Auth.Mtls;
using Xunit;

namespace WoD.Sdk.Beta.Be.Web.Tests.Http;

/// <summary>Proves <c>AddMutualTls</c> presents the client certificate on the TLS handshake, against a Kestrel host that requires one.</summary>
public sealed class MutualTlsTests
{
    private const string ClientName = "mtls";

    [Theory]
    [InlineData("certificate")]
    [InlineData("pfx path")]
    public async Task MutualTls_ShouldAttachTheClientCertificate(string source)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var (clientCertificate, clientPfx) = CreateCertificate("CN=wod-sdk-client", server: false);
        using var clientLease = clientCertificate;
        var pfxPath = NewPfxPath();
        try
        {
            if (source == "pfx path")
                await File.WriteAllBytesAsync(pfxPath, clientPfx, deadline.Token);

            var seen = await ServerSeesAsync(options =>
            {
                if (source == "pfx path")
                {
                    options.CertificatePath = pfxPath;
                    options.CertificatePassword = "secret";
                }
                else
                {
                    options.ClientCertificate = clientCertificate;
                }
            }, deadline.Token);

            seen.Should().Be(clientCertificate.Thumbprint, "the server saw the certificate the client was configured with");
        }
        finally
        {
            File.Delete(pfxPath);
        }
    }

    [Fact]
    public async Task MutualTls_ShouldPreferTheLoadedCertificateOverThePath()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var (clientCertificate, _) = CreateCertificate("CN=wod-sdk-client", server: false);
        var (otherCertificate, otherPfx) = CreateCertificate("CN=wod-sdk-other", server: false);
        using var clientLease = clientCertificate;
        using var otherLease = otherCertificate;
        otherCertificate.Thumbprint.Should().NotBe(clientCertificate.Thumbprint, "the path must name a different certificate for the test to tell them apart");
        var pfxPath = NewPfxPath();
        try
        {
            await File.WriteAllBytesAsync(pfxPath, otherPfx, deadline.Token);

            var seen = await ServerSeesAsync(options =>
            {
                options.ClientCertificate = clientCertificate;
                options.CertificatePath = pfxPath;
                options.CertificatePassword = "secret";
            }, deadline.Token);

            seen.Should().Be(clientCertificate.Thumbprint, "the loaded certificate wins over the path, as auth.md states");
        }
        finally
        {
            File.Delete(pfxPath);
        }
    }

    [Fact]
    public void MutualTls_ShouldAttachTheCertificate_ThroughTheCertificateOverload()
    {
        var (clientCertificate, _) = CreateCertificate("CN=wod-sdk-client", server: false);
        using var clientLease = clientCertificate;
        var services = new ServiceCollection();
        services.AddHttpClient(ClientName).AddMutualTls(clientCertificate);
        using var provider = services.BuildServiceProvider();

        // The overload has no switch to accept the test server's self-signed certificate, so read the primary handler instead of handshaking.
        using var chain = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(ClientName);
        var primary = chain;
        while (primary is DelegatingHandler { InnerHandler: not null } wrapper)
            primary = wrapper.InnerHandler;

        var sockets = primary.Should().BeOfType<SocketsHttpHandler>().Subject;
        sockets.SslOptions.ClientCertificates.Should().NotBeNull();
        sockets.SslOptions.ClientCertificates!.Cast<X509Certificate>().Select(certificate => certificate.GetCertHashString())
            .Should().Equal([clientCertificate.GetCertHashString()], "the overload presents the certificate it was given");
    }

    private static string NewPfxPath() => Path.Combine(Path.GetTempPath(), $"wod-mtls-{Guid.NewGuid():N}.pfx");

    /// <summary>Starts a Kestrel host that requires a client certificate, calls it through <c>AddMutualTls</c> and returns the thumbprint the server saw.</summary>
    private static async Task<string> ServerSeesAsync(Action<MutualTlsOptions> configure, CancellationToken cancellationToken)
    {
        var (serverCertificate, _) = CreateCertificate("CN=localhost", server: true);
        using var serverLease = serverCertificate;

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(https =>
        {
            https.ServerCertificate = serverCertificate;
            // The handshake fails unless the client presents a certificate; the test then reads which one arrived.
            https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
            https.AllowAnyClientCertificate();
        })));
        await using var app = builder.Build();
        app.MapGet("/who", (HttpContext context) => context.Connection.ClientCertificate?.Thumbprint ?? "none");
        await app.StartAsync(cancellationToken);

        var services = new ServiceCollection();
        services.AddHttpClient(ClientName).AddMutualTls(options =>
        {
            configure(options);
            options.DangerousAcceptAnyServerCertificate = true;
        });
        await using var provider = services.BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClientName);

        return await client.GetStringAsync(new Uri(new Uri(app.Urls.Single()), "/who"), cancellationToken);
    }

    /// <summary>A self-signed certificate with a private key, round-tripped through PKCS#12 so every platform's TLS stack can use the key; returns the PKCS#12 bytes (password <c>secret</c>) too.</summary>
    private static (X509Certificate2 Certificate, byte[] Pfx) CreateCertificate(string subject, bool server)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2")], critical: false));
        if (server)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddDnsName("localhost");
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
        }

        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));

        var pfx = ephemeral.Export(X509ContentType.Pfx, "secret");

        return (X509CertificateLoader.LoadPkcs12(pfx, "secret"), pfx);
    }
}
