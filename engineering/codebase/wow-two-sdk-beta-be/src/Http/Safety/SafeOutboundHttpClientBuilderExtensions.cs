using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using WoW.Two.Sdk.Beta.Be.Http.Safety.Handlers;
using WoW.Two.Sdk.Beta.Be.Http.Safety.Validators;

namespace WoW.Two.Sdk.Beta.Be.Http.Safety;

/// <summary>Provides factory-managed HTTP clients with explicit destination protection.</summary>
public static class SafeOutboundHttpClientBuilderExtensions
{
    /// <summary>Restricts destinations and disables redirects, proxies and shared cookies.</summary>
    /// <remarks>
    /// Registers the primary transport. Do not replace it or enable redirects/proxies afterward.
    /// Resolve redirects explicitly through this client so every destination is checked.
    /// No HTTP/3 is permitted because its connections bypass the TCP callback.
    /// </remarks>
    /// <param name="builder">The named or typed client registration.</param>
    /// <param name="configure">Optional destination policy.</param>
    public static IHttpClientBuilder AddSafeOutboundHttp(
        this IHttpClientBuilder builder,
        Action<OutboundHttpOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var options = new OutboundHttpOptions();
        configure?.Invoke(options);
        OutboundHttpOptions snapshot = Snapshot(options, nameof(configure));

        builder.ConfigurePrimaryHttpMessageHandler(() => CreatePrimaryHandler(snapshot));
        return builder.AddHttpMessageHandler(() => new OutboundDestinationHandler(snapshot));
    }

    /// <summary>Restricts destinations and disables redirects, proxies and shared cookies, with the policy filled from services.</summary>
    /// <remarks>
    /// Builds the policy snapshot each time the factory creates the primary handler, so <paramref name="configure"/> can read
    /// options resolved through the provider, such as host configuration that lives only in DI. Every check and the
    /// snapshot semantics of the overload without a provider hold: later changes to the filled options do not reach the handler,
    /// and an invalid allowed host throws when the handler is created rather than at registration.
    /// </remarks>
    /// <param name="builder">The named or typed client registration.</param>
    /// <param name="configure">Fills the destination policy from the provider the handler is created with.</param>
    public static IHttpClientBuilder AddSafeOutboundHttp(
        this IHttpClientBuilder builder,
        Action<IServiceProvider, OutboundHttpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configure);

        builder.Services.Configure<HttpClientFactoryOptions>(builder.Name, factory =>
            factory.HttpMessageHandlerBuilderActions.Add(handlers =>
            {
                var options = new OutboundHttpOptions();
                configure(handlers.Services, options);
                OutboundHttpOptions snapshot = Snapshot(options, nameof(configure));

                handlers.PrimaryHandler = CreatePrimaryHandler(snapshot);
                handlers.AdditionalHandlers.Add(new OutboundDestinationHandler(snapshot));
            }));
        return builder;
    }

    /// <summary>Copies the policy, normalizing and checking every allowed host, so later changes to <paramref name="options"/> do not reach it.</summary>
    /// <param name="options">The policy the caller filled.</param>
    /// <param name="configureParameterName">The parameter name an invalid allowed host is reported against.</param>
    private static OutboundHttpOptions Snapshot(OutboundHttpOptions options, string configureParameterName)
    {
        var snapshot = new OutboundHttpOptions
        {
            RequireHttps = options.RequireHttps,
            AllowPrivateNetworkTargets = options.AllowPrivateNetworkTargets
        };
        foreach (string host in options.AllowedHosts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(host);
            if (Uri.CheckHostName(host.TrimEnd('.')) == UriHostNameType.Unknown)
            {
                throw new ArgumentException("Allowed hosts must be exact host names or IP literals.", configureParameterName);
            }
            snapshot.AllowedHosts.Add(new UriBuilder(Uri.UriSchemeHttps, host).Uri.IdnHost.TrimEnd('.'));
        }

        return snapshot;
    }

    /// <summary>Creates the primary transport that never redirects, proxies or shares cookies, and dials only permitted addresses.</summary>
    /// <param name="snapshot">The policy snapshot; private network targets skip the address check.</param>
    private static SocketsHttpHandler CreatePrimaryHandler(OutboundHttpOptions snapshot)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        if (!snapshot.AllowPrivateNetworkTargets)
        {
            handler.ConnectCallback = ConnectAsync;
        }
        return handler;
    }

    /// <summary>Resolves the target and connects only to addresses the outbound policy permits.</summary>
    /// <remarks>Shared by every guarded client, including webhook delivery, so one address policy applies.</remarks>
    /// <param name="context">The connection target.</param>
    /// <param name="cancellationToken">Cancels resolution and connection.</param>
    internal static async ValueTask<Stream> ConnectAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        DnsEndPoint endpoint = context.DnsEndPoint;
        IPAddress[] addresses = await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);
        var validator = new OutboundAddressValidator();
        IPAddress[] allowed = Array.FindAll(addresses, validator.IsAllowed);
        if (allowed.Length == 0)
        {
            throw new OutboundAddressBlockedException(endpoint.Host);
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, endpoint.Port, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
