using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using WoD.Sdk.Beta.Be.Comms.Email;

namespace WoD.Sdk.Beta.Be.Comms.Email.MailKit;

/// <summary>Integrates an SMTP relay through MailKit as the email provider.</summary>
public sealed class MailKitEmailBroker : IEmailBroker
{
    private readonly MailKitEmailOptions _smtpOptions;
    private readonly EmailOptions _emailOptions;
    private readonly Func<ISmtpClient> _clientFactory;

    /// <summary>Creates the sender from SMTP and email defaults.</summary>
    /// <param name="smtpOptions">SMTP connection settings.</param>
    /// <param name="emailOptions">Cross-provider defaults (From / Reply-To).</param>
    public MailKitEmailBroker(MailKitEmailOptions smtpOptions, EmailOptions emailOptions)
        : this(smtpOptions, emailOptions, static () => new SmtpClient())
    {
    }

    /// <summary>Creates the sender over a given SMTP client factory, the seam the tests use.</summary>
    internal MailKitEmailBroker(MailKitEmailOptions smtpOptions, EmailOptions emailOptions, Func<ISmtpClient> clientFactory)
    {
        ArgumentNullException.ThrowIfNull(smtpOptions);
        ArgumentNullException.ThrowIfNull(emailOptions);
        ArgumentNullException.ThrowIfNull(clientFactory);
        _smtpOptions = smtpOptions;
        _emailOptions = emailOptions;
        _clientFactory = clientFactory;
    }

    /// <inheritdoc />
    public async Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var from = message.From ?? _emailOptions.DefaultFrom;
        if (from is null)
        {
            return new EmailSendResult { Success = false, FailureReason = "no_from_address" };
        }

        if (string.IsNullOrWhiteSpace(_smtpOptions.Host))
        {
            return new EmailSendResult { Success = false, FailureReason = "smtp_host_not_configured" };
        }

        if (_smtpOptions.IsInsecureTransport && !_smtpOptions.AllowInsecureTransport)
        {
            return new EmailSendResult { Success = false, FailureReason = "smtp_insecure_transport_not_allowed" };
        }

        try
        {
            var mime = BuildMime(message, from);
            using var client = _clientFactory();
            await client.ConnectAsync(_smtpOptions.Host, _smtpOptions.Port, _smtpOptions.ResolvedSecureSocket, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(_smtpOptions.Username))
            {
                await client.AuthenticateAsync(
                    _smtpOptions.Username,
                    _smtpOptions.Password ?? string.Empty,
                    cancellationToken).ConfigureAwait(false);
            }

            var serverResponse = await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
            await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
            return new EmailSendResult { Success = true, ProviderMessageId = serverResponse };
        }
        catch (ParseException exception)
        {
            return new EmailSendResult { Success = false, FailureReason = $"invalid_message: {exception.Message}" };
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return new EmailSendResult { Success = false, FailureReason = exception.Message };
        }
    }

    private MimeMessage BuildMime(EmailMessage message, EmailAddress from)
    {
        var mime = new MimeMessage();
        mime.From.Add(ToMailbox(from));

        var replyTo = message.ReplyTo ?? _emailOptions.DefaultReplyTo;
        if (replyTo is not null)
        {
            mime.ReplyTo.Add(ToMailbox(replyTo));
        }

        foreach (var recipient in message.To)
        {
            mime.To.Add(ToMailbox(recipient));
        }

        foreach (var recipient in message.Cc ?? [])
        {
            mime.Cc.Add(ToMailbox(recipient));
        }

        foreach (var recipient in message.Bcc ?? [])
        {
            mime.Bcc.Add(ToMailbox(recipient));
        }

        mime.Subject = message.Subject;

        var body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        foreach (var attachment in message.Attachments ?? [])
        {
            body.Attachments.Add(attachment.FileName, attachment.Content.ToArray(), ContentType.Parse(attachment.ContentType));
        }

        mime.Body = body.ToMessageBody();
        return mime;
    }

    private static MailboxAddress ToMailbox(EmailAddress address) => new(address.DisplayName, address.Address);
}
