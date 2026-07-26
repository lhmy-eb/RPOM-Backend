namespace Rpom.Application.Abstraction.Email;

/// <summary>One outbound email. Plain-text body for v1 (HTML optional later).</summary>
public sealed record EmailMessage(string ToAddress, string Subject, string Body);

/// <summary>
///     Sends emails via SMTP. Best-effort: implementations must never throw for a disabled config or a
///     single bad recipient — they log and skip. A failed send must never break a publish/approve.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken ct = default);

    Task SendManyAsync(IEnumerable<EmailMessage> messages, CancellationToken ct = default);
}
