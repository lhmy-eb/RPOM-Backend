using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Scheduling.EventHandlers;

/// <summary>
///     On <see cref="ScheduleAssignmentReassignedDomainEvent" /> (published-schedule edit), email the staff
///     removed from the slot and the staff newly assigned (each if they have an email). Application-assembly
///     handler — see <see cref="SchedulePublishedEmailHandler" /> for why.
/// </summary>
public sealed class ScheduleAssignmentReassignedEmailHandler(IDbContext db, IEmailSender email)
    : DomainEventHandler<ScheduleAssignmentReassignedDomainEvent>
{
    public override async Task Handle(ScheduleAssignmentReassignedDomainEvent domainEvent, CancellationToken ct = default)
    {
        var staffIds = new[] { domainEvent.PreviousStaffAccountId, domainEvent.NewStaffAccountId }
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        if (staffIds.Count == 0)
        {
            return;
        }

        var byId = await db.StaffAccounts
            .Where(s => staffIds.Contains(s.Id) && s.Email != null && s.Email != "")
            .Select(s => new { s.Id, s.Email, s.FullName })
            .ToDictionaryAsync(s => s.Id, ct);

        string week = domainEvent.WeekStartDate.ToString("dd/MM/yyyy");
        var messages = new List<EmailMessage>();

        if (domainEvent.PreviousStaffAccountId is int prev && byId.TryGetValue(prev, out var prevStaff))
        {
            messages.Add(new EmailMessage(
                prevStaff.Email!,
                $"Thay đổi lịch làm việc tuần {week}",
                $"Chào {prevStaff.FullName},\n\nMột ca của bạn trong tuần {week} đã được chuyển cho người khác. "
                + "Vui lòng đăng nhập để xem lịch cập nhật.\n\nRPOM"));
        }

        if (domainEvent.NewStaffAccountId is int next && byId.TryGetValue(next, out var newStaff))
        {
            messages.Add(new EmailMessage(
                newStaff.Email!,
                $"Bạn được phân công ca mới tuần {week}",
                $"Chào {newStaff.FullName},\n\nBạn vừa được phân công thêm một ca trong tuần {week}. "
                + "Vui lòng đăng nhập để xem chi tiết.\n\nRPOM"));
        }

        await email.SendManyAsync(messages, ct);
    }
}
