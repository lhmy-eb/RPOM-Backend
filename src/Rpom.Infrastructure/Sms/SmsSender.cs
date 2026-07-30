using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Sms;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.Sms;

/// <summary>
///     Sends SMS by POSTing JSON to a configurable HTTP gateway. Reads config each call (no cache).
///     No-ops when SMS disabled / gateway URL unset / phone empty. Never throws — logs and swallows so a
///     failed send never breaks the caller (e.g. reservation creation). Wire your provider by pointing
///     <c>sms.gateway_url</c> at an endpoint that accepts {to, message, sender} and (optionally) a Bearer key.
/// </summary>
internal sealed class SmsSender(HttpClient http, IConfigValueService config, ILogger<SmsSender> logger) : ISmsSender
{
    public async Task SendAsync(SmsMessage message, CancellationToken ct = default)
    {
        if (!await config.GetBoolAsync(ConfigCodes.SmsEnabled, false, ct))
        {
            logger.LogInformation("SMS disabled — skipping send to {To}", message.ToPhone);
            return;
        }

        string url = await config.GetStringAsync(ConfigCodes.SmsGatewayUrl, "", ct);
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(message.ToPhone))
        {
            logger.LogWarning("SMS skipped — gateway URL or recipient empty (to={To})", message.ToPhone);
            return;
        }

        string apiKey = await config.GetStringAsync(ConfigCodes.SmsApiKey, "", ct);
        string sender = await config.GetStringAsync(ConfigCodes.SmsSenderName, "RPOM", ct);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(new { to = message.ToPhone, message = message.Body, sender })
            };
            if (!string.IsNullOrWhiteSpace(apiKey))
            {
                req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {apiKey}");
            }

            using HttpResponseMessage res = await http.SendAsync(req, ct);
            if (res.IsSuccessStatusCode)
            {
                logger.LogInformation("SMS sent to {To}", message.ToPhone);
            }
            else
            {
                logger.LogError("SMS gateway returned {Status} for {To}", (int)res.StatusCode, message.ToPhone);
            }
        }
        catch (Exception ex)
        {
            // Best-effort: log and swallow so an SMS failure never breaks the business action.
            logger.LogError(ex, "SMS send failed to {To}", message.ToPhone);
        }
    }
}
