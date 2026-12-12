using MailKit.Security;

namespace WoD.Sdk.Beta.Be.Comms.Email.MailKit;

/// <summary>Holds sMTP connection settings for the MailKit sender.</summary>
public sealed record MailKitEmailOptions
{
    /// <summary>SMTP host. Required.</summary>
    public string Host { get; set; } = "";

    /// <summary>SMTP port. Default 587 (submission with STARTTLS).</summary>
    public int Port { get; set; } = 587;

    /// <summary>TLS negotiation mode; null follows the port: <see cref="SecureSocketOptions.SslOnConnect"/> on 465, else <see cref="SecureSocketOptions.StartTls"/>.</summary>
    /// <remarks><c>None</c>, <c>Auto</c> and <c>StartTlsWhenAvailable</c> can fall back to clear text, so they need <see cref="AllowInsecureTransport"/>.</remarks>
    public SecureSocketOptions? SecureSocket { get; set; }

    /// <summary>Allow a mode that can send in clear text (a dev relay such as Mailpit); credentials may then cross the network unencrypted. Default false.</summary>
    public bool AllowInsecureTransport { get; set; }

    /// <summary>Gets the mode the broker connects with: <see cref="SecureSocket"/>, else the one the port implies.</summary>
    public SecureSocketOptions ResolvedSecureSocket
        => SecureSocket ?? (Port == 465 ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls);

    /// <summary>Gets whether the resolved mode can fall back to clear text.</summary>
    public bool IsInsecureTransport
        => ResolvedSecureSocket is SecureSocketOptions.None or SecureSocketOptions.Auto or SecureSocketOptions.StartTlsWhenAvailable;

    /// <summary>SMTP username. Leave empty for unauthenticated relays (dev mailpit/mailhog).</summary>
    public string? Username { get; set; }

    /// <summary>SMTP password / app password / API key.</summary>
    public string? Password { get; set; }
}
