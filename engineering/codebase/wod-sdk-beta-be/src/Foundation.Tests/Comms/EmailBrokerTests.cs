using System.Net;
using System.Reflection;
using System.Text;
using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using AwesomeAssertions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using WoD.Sdk.Beta.Be.Comms.Email;
using WoD.Sdk.Beta.Be.Comms.Email.MailKit;
using WoD.Sdk.Beta.Be.Comms.Email.SendGrid;
using WoD.Sdk.Beta.Be.Comms.Email.Ses;
using Xunit;

namespace WoD.Sdk.Beta.Be.Foundation.Tests.Comms;

/// <summary>The email brokers against recording clients, no server: the message each builds, the attachments, and how failures map to a result.</summary>
public sealed class EmailBrokerTests
{
    private static readonly EmailOptions Defaults = new() { DefaultFrom = new EmailAddress { Address = "no-reply@example.com", DisplayName = "My App" } };

    [Fact]
    public async Task MailKit_ShouldBuildTheMessageAndSendItThroughTheClient()
    {
        var smtp = new SmtpRecorder("250 queued as 42");
        var broker = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com", Username = "u", Password = "p" });
        var message = new EmailMessage
        {
            To = [new EmailAddress { Address = "to@example.com", DisplayName = "To" }],
            Cc = [new EmailAddress { Address = "cc@example.com" }],
            Bcc = [new EmailAddress { Address = "bcc@example.com" }],
            ReplyTo = new EmailAddress { Address = "help@example.com" },
            Subject = "Welcome",
            TextBody = "Hi",
            HtmlBody = "<p>Hi</p>",
            Attachments = [new EmailAttachment { FileName = "terms.pdf", ContentType = "application/pdf", Content = Encoding.ASCII.GetBytes("%PDF-1") }],
        };

        var result = await broker.SendAsync(message);

        result.Should().BeEquivalentTo(new EmailSendResult { Success = true, ProviderMessageId = "250 queued as 42" });
        smtp.Calls.Select(call => call.Name).Should().Equal("ConnectAsync", "AuthenticateAsync", "SendAsync", "DisconnectAsync");
        smtp.Calls[0].Args.Should().StartWith(["smtp.example.com", 587]);
        smtp.Calls[1].Args.OfType<string>().Should().Equal("u", "p");
        var mime = smtp.Sent.Single();
        mime.From.Mailboxes.Single().Should().BeEquivalentTo(new MailboxAddress("My App", "no-reply@example.com"));
        mime.To.Mailboxes.Single().Address.Should().Be("to@example.com");
        mime.To.Mailboxes.Single().Name.Should().Be("To");
        mime.Cc.Mailboxes.Single().Address.Should().Be("cc@example.com");
        mime.Bcc.Mailboxes.Single().Address.Should().Be("bcc@example.com");
        mime.ReplyTo.Mailboxes.Single().Address.Should().Be("help@example.com");
        mime.Subject.Should().Be("Welcome");
        mime.TextBody.Should().Be("Hi");
        mime.HtmlBody.Should().Be("<p>Hi</p>");
        var attachment = mime.Attachments.Should().ContainSingle().Which.Should().BeOfType<MimePart>().Subject;
        attachment.FileName.Should().Be("terms.pdf");
        attachment.ContentType.MimeType.Should().Be("application/pdf");
        using var content = new MemoryStream();
        attachment.Content!.DecodeTo(content);
        content.ToArray().Should().Equal(Encoding.ASCII.GetBytes("%PDF-1"));
    }

    [Fact]
    public async Task MailKit_ShouldSkipAuthentication_WhenNoUsernameIsSet()
    {
        var smtp = new SmtpRecorder("ok");
        var broker = MailKitBroker(smtp, new MailKitEmailOptions { Host = "relay.local", AllowInsecureTransport = true, SecureSocket = SecureSocketOptions.None });

        (await broker.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).Success.Should().BeTrue();

        smtp.Calls.Select(call => call.Name).Should().Equal("ConnectAsync", "SendAsync", "DisconnectAsync");
    }

    [Fact]
    public async Task MailKit_ShouldFail_WhenThereIsNoFromAddressOrNoHost()
    {
        var smtp = new SmtpRecorder("ok");
        var noFrom = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com" }, new EmailOptions());
        var noHost = MailKitBroker(smtp, new MailKitEmailOptions { Host = " " });

        (await noFrom.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).FailureReason.Should().Be("no_from_address");
        (await noHost.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).FailureReason.Should().Be("smtp_host_not_configured");
        smtp.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData("not an address")]
    [InlineData("a@@example.com")]
    public async Task MailKit_ShouldAnswerAFailure_WhenARecipientAddressCannotBeBuilt(string address)
    {
        var smtp = new SmtpRecorder("ok");
        var broker = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com" });
        var message = new EmailMessage { To = [new EmailAddress { Address = address }], Subject = "Hi", TextBody = "Hi" };

        var result = await broker.SendAsync(message);

        result.Success.Should().BeFalse();
        result.FailureReason.Should().NotBeNullOrEmpty();
        smtp.Calls.Should().BeEmpty("nothing is sent when the message cannot be built");
    }

    [Fact]
    public async Task MailKit_ShouldAnswerInvalidMessage_WhenAnAttachmentContentTypeIsUnparsable()
    {
        var smtp = new SmtpRecorder("ok");
        var broker = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com" });
        var message = EmailMessage.Create("to@example.com", "Hi", "Hi") with
        {
            Attachments = [new EmailAttachment { FileName = "a.bin", ContentType = "///", Content = new byte[] { 1 } }],
        };

        var result = await broker.SendAsync(message);

        result.Success.Should().BeFalse();
        result.FailureReason.Should().StartWith("invalid_message: ");
    }

    [Fact]
    public async Task MailKit_ShouldMapATransportFailureToAResult_ButLetTheCallersCancellationThrough()
    {
        var failing = new SmtpRecorder("ok") { ConnectFailure = new IOException("connection refused") };
        var broker = MailKitBroker(failing, new MailKitEmailOptions { Host = "smtp.example.com" });

        var result = await broker.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"));
        result.Should().BeEquivalentTo(new EmailSendResult { Success = false, FailureReason = "connection refused" });

        var timedOut = MailKitBroker(new SmtpRecorder("ok") { ConnectFailure = new OperationCanceledException() }, new MailKitEmailOptions { Host = "smtp.example.com" });
        (await timedOut.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).Success.Should().BeFalse("a timeout the caller did not ask for is a failure");

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var cancelling = MailKitBroker(new SmtpRecorder("ok") { ConnectFailure = new OperationCanceledException(cancelled.Token) }, new MailKitEmailOptions { Host = "smtp.example.com" });
        await cancelling.Invoking(b => b.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"), cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(587, SecureSocketOptions.StartTls)]
    [InlineData(25, SecureSocketOptions.StartTls)]
    [InlineData(465, SecureSocketOptions.SslOnConnect)]
    public async Task MailKit_ShouldRequireTls_ByDefault(int port, SecureSocketOptions expected)
    {
        var smtp = new SmtpRecorder("ok");
        var broker = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com", Port = port, Username = "u", Password = "p" });

        (await broker.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).Success.Should().BeTrue();

        smtp.Calls[0].Args[2].Should().Be(expected);
    }

    [Theory]
    [InlineData(SecureSocketOptions.None)]
    [InlineData(SecureSocketOptions.Auto)]
    [InlineData(SecureSocketOptions.StartTlsWhenAvailable)]
    public async Task MailKit_ShouldRefuseAnInsecureMode_UnlessTheOptionIsSet(SecureSocketOptions insecure)
    {
        var smtp = new SmtpRecorder("ok");
        var refused = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com", Username = "u", Password = "p", SecureSocket = insecure });
        var allowed = MailKitBroker(smtp, new MailKitEmailOptions { Host = "smtp.example.com", Username = "u", Password = "p", SecureSocket = insecure, AllowInsecureTransport = true });

        (await refused.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).FailureReason.Should().Be("smtp_insecure_transport_not_allowed");
        smtp.Calls.Should().BeEmpty("no connection is opened, so no credential leaves");
        (await allowed.SendAsync(EmailMessage.Create("to@example.com", "Hi", "Hi"))).Success.Should().BeTrue();
        smtp.Calls[0].Args[2].Should().Be(insecure);
    }

    [Fact]
    public void MailKit_ShouldRefuseAnInsecureModeAtStartup_UnlessTheOptionIsSet()
    {
        var services = new ServiceCollection().AddMailKitEmailBroker(o => { o.Host = "relay.local"; o.SecureSocket = SecureSocketOptions.None; });
        using var provider = services.BuildServiceProvider();
        provider.Invoking(p => p.GetRequiredService<MailKitEmailOptions>()).Should().Throw<Microsoft.Extensions.Options.OptionsValidationException>().WithMessage("*AllowInsecureTransport*");

        var allowed = new ServiceCollection().AddMailKitEmailBroker(o => { o.Host = "relay.local"; o.SecureSocket = SecureSocketOptions.None; o.AllowInsecureTransport = true; });
        using var allowedProvider = allowed.BuildServiceProvider();
        allowedProvider.GetRequiredService<MailKitEmailOptions>().SecureSocket.Should().Be(SecureSocketOptions.None);

        var secure = new ServiceCollection().AddMailKitEmailBroker(o => o.Host = "smtp.example.com");
        using var secureProvider = secure.BuildServiceProvider();
        secureProvider.GetRequiredService<MailKitEmailOptions>().SecureSocket.Should().BeNull("the mode follows the port until it is set");
    }

    [Fact]
    public async Task Ses_ShouldMapTheMessageToASimpleSend()
    {
        SendEmailRequest? sent = null;
        var client = ScriptedProxy.Create<IAmazonSimpleEmailServiceV2>((method, args) =>
        {
            sent = (SendEmailRequest)args[0]!;
            return Task.FromResult(new SendEmailResponse { MessageId = "ses-1" });
        });
        var broker = new SesEmailBroker(client, Defaults with { DefaultReplyTo = new EmailAddress { Address = "help@example.com" } });
        var message = new EmailMessage
        {
            To = [new EmailAddress { Address = "a@example.com" }, new EmailAddress { Address = "b@example.com" }],
            Cc = [new EmailAddress { Address = "c@example.com" }],
            From = new EmailAddress { Address = "sales@example.com" },
            Subject = "Welcome",
            TextBody = "Hi",
            HtmlBody = "<p>Hi</p>",
        };

        var result = await broker.SendAsync(message);

        result.Should().BeEquivalentTo(new EmailSendResult { Success = true, ProviderMessageId = "ses-1" });
        sent!.FromEmailAddress.Should().Be("sales@example.com");
        sent.Destination.ToAddresses.Should().Equal("a@example.com", "b@example.com");
        sent.Destination.CcAddresses.Should().Equal("c@example.com");
        sent.Destination.BccAddresses.Should().BeEmpty();
        sent.ReplyToAddresses.Should().Equal("help@example.com");
        sent.Content.Simple.Subject.Data.Should().Be("Welcome");
        sent.Content.Simple.Body.Text.Data.Should().Be("Hi");
        sent.Content.Simple.Body.Html.Data.Should().Be("<p>Hi</p>");
    }

    [Fact]
    public async Task Ses_ShouldFail_WhenThereIsNoFromAddress_AnAttachmentIsGiven_OrTheClientThrows()
    {
        var calls = 0;
        var client = ScriptedProxy.Create<IAmazonSimpleEmailServiceV2>((_, _) =>
        {
            calls++;
            return Task.FromException<SendEmailResponse>(new AmazonSimpleEmailServiceV2Exception("MessageRejected"));
        });

        (await new SesEmailBroker(client, new EmailOptions()).SendAsync(EmailMessage.Create("a@example.com", "Hi", "Hi"))).FailureReason.Should().Be("no_from_address");
        var withFile = EmailMessage.Create("a@example.com", "Hi", "Hi") with { Attachments = [new EmailAttachment { FileName = "a.txt", ContentType = "text/plain", Content = new byte[] { 1 } }] };
        (await new SesEmailBroker(client, Defaults).SendAsync(withFile)).FailureReason.Should().Be("attachments_not_supported_by_ses_simple_send");
        calls.Should().Be(0);

        var failed = await new SesEmailBroker(client, Defaults).SendAsync(EmailMessage.Create("a@example.com", "Hi", "Hi"));
        failed.Should().BeEquivalentTo(new EmailSendResult { Success = false, FailureReason = "MessageRejected" });
    }

    [Fact]
    public async Task SendGrid_ShouldMapTheMessageAndReadTheMessageId()
    {
        global::SendGrid.Helpers.Mail.SendGridMessage? sent = null;
        var headers = new HttpResponseMessage().Headers;
        headers.TryAddWithoutValidation("X-Message-Id", "sg-9");
        var client = ScriptedProxy.Create<global::SendGrid.ISendGridClient>((method, args) =>
        {
            sent = (global::SendGrid.Helpers.Mail.SendGridMessage)args[0]!;
            return Task.FromResult(new global::SendGrid.Response(HttpStatusCode.Accepted, new StringContent(string.Empty), headers));
        });
        var broker = new SendGridEmailBroker(client, Defaults with { DefaultReplyTo = new EmailAddress { Address = "help@example.com" } });
        var message = new EmailMessage
        {
            To = [new EmailAddress { Address = "a@example.com", DisplayName = "A" }],
            Cc = [new EmailAddress { Address = "c@example.com" }],
            Bcc = [new EmailAddress { Address = "d@example.com" }],
            Subject = "Welcome",
            TextBody = "Hi",
            HtmlBody = "<p>Hi</p>",
            Attachments = [new EmailAttachment { FileName = "a.txt", ContentType = "text/plain", Content = Encoding.ASCII.GetBytes("abc") }],
        };

        var result = await broker.SendAsync(message);

        result.Should().BeEquivalentTo(new EmailSendResult { Success = true, ProviderMessageId = "sg-9" });
        sent!.From.Email.Should().Be("no-reply@example.com");
        sent.From.Name.Should().Be("My App");
        sent.Personalizations.Single().Tos.Single().Email.Should().Be("a@example.com");
        sent.Personalizations.Single().Ccs.Single().Email.Should().Be("c@example.com");
        sent.Personalizations.Single().Bccs.Single().Email.Should().Be("d@example.com");
        sent.ReplyTo.Email.Should().Be("help@example.com");
        sent.Subject.Should().Be("Welcome");
        sent.PlainTextContent.Should().Be("Hi");
        sent.HtmlContent.Should().Be("<p>Hi</p>");
        var file = sent.Attachments.Should().ContainSingle().Which;
        (file.Filename, file.Type, file.Content).Should().Be(("a.txt", "text/plain", Convert.ToBase64String("abc"u8)));
    }

    [Fact]
    public async Task SendGrid_ShouldFail_WhenThereIsNoFrom_TheApiRejects_OrTheClientThrows()
    {
        var rejecting = ScriptedProxy.Create<global::SendGrid.ISendGridClient>((_, _) =>
            Task.FromResult(new global::SendGrid.Response(HttpStatusCode.BadRequest, new StringContent("{\"errors\":[\"bad\"]}"), new HttpResponseMessage().Headers)));
        var throwing = ScriptedProxy.Create<global::SendGrid.ISendGridClient>((_, _) => Task.FromException<global::SendGrid.Response>(new HttpRequestException("dns")));

        (await new SendGridEmailBroker(rejecting, new EmailOptions()).SendAsync(EmailMessage.Create("a@example.com", "Hi", "Hi"))).FailureReason.Should().Be("no_from_address");
        (await new SendGridEmailBroker(rejecting, Defaults).SendAsync(EmailMessage.Create("a@example.com", "Hi", "Hi"))).FailureReason.Should().Be("sendgrid_400: {\"errors\":[\"bad\"]}");
        (await new SendGridEmailBroker(throwing, Defaults).SendAsync(EmailMessage.Create("a@example.com", "Hi", "Hi"))).FailureReason.Should().Be("dns");
    }

    private static MailKitEmailBroker MailKitBroker(SmtpRecorder smtp, MailKitEmailOptions options, EmailOptions? defaults = null)
        => new(options, defaults ?? Defaults, smtp.Client);

    /// <summary>A fake SMTP client: records each call and the messages sent, and fails the connect when told to.</summary>
    private sealed class SmtpRecorder
    {
        public SmtpRecorder(string serverResponse)
        {
            Client = () => ScriptedProxy.Create<ISmtpClient>((method, args) =>
            {
                if (method.Name != nameof(IDisposable.Dispose))
                    Calls.Add((method.Name, args));

                if (method.Name == "ConnectAsync" && ConnectFailure is not null)
                    return Task.FromException(ConnectFailure);

                if (method.Name != "SendAsync")
                    return null;

                Sent.Add((MimeMessage)args[0]!);
                return Task.FromResult(serverResponse);
            });
        }

        public Func<ISmtpClient> Client { get; }

        public List<(string Name, object?[] Args)> Calls { get; } = [];

        public List<MimeMessage> Sent { get; } = [];

        public Exception? ConnectFailure { get; init; }
    }
}
