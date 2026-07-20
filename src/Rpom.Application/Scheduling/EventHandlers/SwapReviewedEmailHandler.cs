using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Scheduling.EventHandlers;

/// <summary>
///     Manager approved/rejected a swap — tell both staff. Rejection includes the note when present.
///     Application-assembly handler (see <see cref="SchedulePublishedEmailHandler" /> for why).
/// </summary>
public sealed class SwapReviewedEmailHandler(IDbContext db, IEmailSender email)
    : DomainEventHandler<SwapReviewedDomainEvent>
{
    public override async Task Handle(SwapReviewedDomainEvent domainEvent, CancellationToken ct = default)
    {
        ShiftSwapRequest? swap = await db.ShiftSwapRequests
            .FirstOrDefaultAsync(r => r.Id == domainEvent.SwapRequestId, ct);
        if (swap is null)
        {
            return;
        }

        var staffIds = new[] { swap.RequesterStaffAccountId, swap.TargetStaffAccountId }.Distinct().ToList();
        List<string> emails = await db.StaffAccounts
            .Where(s => staffIds.Contains(s.Id) && s.Email != null && s.Email != "")
            .Select(s => s.Email!)
            .Distinct()
            .ToListAsync(ct);

        string subject = domainEvent.Approved
            ? "Yêu cầu đổi ca đã được duyệt"
            : "Yêu cầu đổi ca bị từ chối";

        string body = domainEvent.Approved
            ? $"Yêu cầu đổi ca #{swap.Id} đã được duyệt. Ca của bạn đã được cập nhật — "
              + "vui lòng đăng nhập để xem lịch mới.\n\nRPOM"
            : $"Yêu cầu đổi ca #{swap.Id} đã bị từ chối."
              + (string.IsNullOrWhiteSpace(swap.ReviewNote) ? "" : $"\nLý do: {swap.ReviewNote}")
              + "\n\nRPOM";

        await email.SendManyAsync(emails.Select(e => new EmailMessage(e, subject, body)), ct);
    }
}
