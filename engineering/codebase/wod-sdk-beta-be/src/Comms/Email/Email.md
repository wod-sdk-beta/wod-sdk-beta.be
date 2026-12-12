# Comms.Email

Transactional email seam: `IEmailBroker.SendAsync(EmailMessage) → EmailSendResult` (result-typed,
no exceptions except cancellation). One provider registration per app:

| Provider | Registration | Notes |
|---|---|---|
| SMTP (MailKit) | `AddMailKitEmailBroker(o => { o.Host = …; o.Username = …; })` | Any relay; TLS by default (see below); a clear-text dev relay needs `AllowInsecureTransport` |
| SendGrid | `AddSendGridEmailBroker(o => o.ApiKey = …)` | v3 API |
| Amazon SES | `AddSesEmailBroker(o => o.Region = "us-east-1")` | v2 simple send; no attachments yet |

```csharp
builder.Services
    .AddEmailDefaults(o => o.DefaultFrom = new EmailAddress("no-reply@example.com", "My App"))
    .AddMailKitEmailBroker(o => { o.Host = "smtp.example.com"; o.Username = "u"; o.Password = "p"; });

var result = await _email.SendAsync(EmailMessage.Create("user@example.com", "Welcome!", textBody: "Hi."), ct);
```

- `From` resolution: message → `EmailOptions.DefaultFrom` → failure `no_from_address`.
- MailKit TLS: with no `SecureSocket`, port 465 connects `SslOnConnect` and every other port `StartTls`, which fails when the server offers no TLS, so a password never crosses in clear text. `None`, `Auto` and `StartTlsWhenAvailable` can fall back to clear text and need `AllowInsecureTransport = true` (a Mailpit or MailHog relay: `SecureSocket = None`, `AllowInsecureTransport = true`); without it startup validation throws and the broker answers `smtp_insecure_transport_not_allowed` before it connects.
- MailKit builds the message inside the guarded block: an address or attachment content type MimeKit cannot parse answers `invalid_message: <detail>`. A timeout the caller did not request is a failure result; only the caller's own cancellation throws.
- Future per the registry: Mailgun, Postmark, FluentEmail templating, sms/push siblings.
