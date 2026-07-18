using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.Email;

/// <summary>
///     SMTP sender using the built-in <see cref="SmtpClient" /> (dependency-free). Reads config each call
///     (no cache). No-ops when email disabled / host unset. Never throws — logs and swallows failures.
/// </summary>
internal sealed class SmtpEmailSender(IConfigValueService config, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken ct = default)
    {
        if (!await config.GetBoolAsync(ConfigCodes.EmailEnabled, false, ct))
        {
            logger.LogInformation("Email disabled — skipping send to {To}", message.ToAddress);
            return;
        }

        string host = await config.GetStringAsync(ConfigCodes.EmailSmtpHost, "", ct);
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(message.ToAddress))
        {
            logger.LogWarning("Email skipped — host or recipient empty (to={To})", message.ToAddress);
            return;
        }

        int port = await config.GetIntAsync(ConfigCodes.EmailSmtpPort, 587, ct);
        bool ssl = await config.GetBoolAsync(ConfigCodes.EmailEnableSsl, true, ct);
        string user = await config.GetStringAsync(ConfigCodes.EmailSmtpUsername, "", ct);
        string pass = await config.GetStringAsync(ConfigCodes.EmailSmtpPassword, "", ct);
        string fromAddr = await config.GetStringAsync(ConfigCodes.EmailFromAddress, "no-reply@rpom.local", ct);
        string fromName = await config.GetStringAsync(ConfigCodes.EmailFromName, "RPOM", ct);

        try
        {
            using var client = new SmtpClient(host, port) { EnableSsl = ssl };
            if (!string.IsNullOrWhiteSpace(user))
            {
                client.Credentials = new NetworkCredential(user, pass);
            }

            using var mail = new MailMessage(new MailAddress(fromAddr, fromName), new MailAddress(message.ToAddress))
            {
                Subject = message.Subject,
                Body = message.Body,
                IsBodyHtml = false
            };
            await client.SendMailAsync(mail, ct);
            logger.LogInformation("Email sent to {To}: {Subject}", message.ToAddress, message.Subject);
        }
        catch (Exception ex)
        {
            // Best-effort: log and swallow so a mail failure never breaks a publish/approve.
            logger.LogError(ex, "Email send failed to {To}", message.ToAddress);
        }
    }

    public async Task SendManyAsync(IEnumerable<EmailMessage> messages, CancellationToken ct = default)
    {
        foreach (EmailMessage m in messages)
        {
            await SendAsync(m, ct);
        }
    }
}
