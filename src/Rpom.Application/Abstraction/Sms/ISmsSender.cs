namespace Rpom.Application.Abstraction.Sms;

/// <summary>One outbound SMS: destination phone (E.164 or local) + plain-text body.</summary>
public sealed record SmsMessage(string ToPhone, string Body);

/// <summary>
///     Sends SMS via a configurable HTTP gateway. Best-effort: implementations must never throw for a
///     disabled/unconfigured gateway or a single bad number — they log and skip. A failed send must never
///     break the business action that triggered it (e.g. creating a reservation).
/// </summary>
public interface ISmsSender
{
    Task SendAsync(SmsMessage message, CancellationToken ct = default);
}
