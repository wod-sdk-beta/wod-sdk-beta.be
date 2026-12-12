using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using WoD.Sdk.Beta.Be.Comms.Email;
using WoD.Sdk.Beta.Be.Foundation.Options;

namespace WoD.Sdk.Beta.Be.Comms.Email.MailKit;

/// <summary>MailKit SMTP sender registration.</summary>
public static class MailKitEmailServiceCollectionExtensions
{
    /// <summary>Registers <see cref="IEmailBroker"/> backed by SMTP via MailKit; combine with <c>AddEmailDefaults</c> for the default From address.</summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configure">SMTP host / port / credentials.</param>
    public static IServiceCollection AddMailKitEmailBroker(
        this IServiceCollection services,
        Action<MailKitEmailOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.AddEmailOptions(null);
        services.AddValidatedOptions<MailKitEmailOptions>(
            configure,
            builder => builder
                .Validate(options => !string.IsNullOrWhiteSpace(options.Host), "MailKitEmailOptions.Host must not be empty.")
                .Validate(options => options.Port is > 0 and <= 65_535, "MailKitEmailOptions.Port must be between 1 and 65535.")
                .Validate(options => options.SecureSocket is null || Enum.IsDefined(options.SecureSocket.Value), "MailKitEmailOptions.SecureSocket must be a defined mode.")
                .Validate(options => !options.IsInsecureTransport || options.AllowInsecureTransport, "MailKitEmailOptions.SecureSocket can fall back to clear text; set AllowInsecureTransport to accept that."));
        services.TryAddSingleton<IEmailBroker, MailKitEmailBroker>();
        return services;
    }
}
