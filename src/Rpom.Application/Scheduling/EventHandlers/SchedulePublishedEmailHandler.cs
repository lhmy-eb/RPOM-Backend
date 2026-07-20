using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Scheduling.EventHandlers;

/// <summary>
///     On <see cref="SchedulePublishedDomainEvent" /> (dispatched by the outbox job), email each distinct
///     assigned staff member who has an email address. Lives in the Application assembly because
///     <c>DomainEventHandlersFactory</c> scans <c>AssemblyReference.Assembly</c> (Rpom.Application) — a
///     handler placed in Infrastructure would never be discovered.
/// </summary>
public sealed class SchedulePublishedEmailHandler(IDbContext db, IEmailSender email)
    : DomainEventHandler<SchedulePublishedDomainEvent>
{
    public override async Task Handle(SchedulePublishedDomainEvent domainEvent, CancellationToken ct = default)
    {
        Schedule? schedule = await db.Schedules.FirstOrDefaultAsync(s => s.Id == domainEvent.ScheduleId, ct);
        if (schedule is null)
        {
            return;
        }

        // Distinct assigned staff with a non-empty email.
        List<Recipient> recipients = await (
            from a in db.ScheduleAssignments
            join st in db.StaffAccounts on a.StaffAccountId equals (int?)st.Id
            where a.ScheduleId == domainEvent.ScheduleId
                  && a.StaffAccountId != null
                  && st.Email != null && st.Email != ""
            select new Recipient(st.Email!, st.FullName))
            .Distinct()
            .ToListAsync(ct);

        var messages = recipients.Select(r => new EmailMessage(
            r.Email,
            $"Lịch làm việc tuần {schedule.WeekStartDate:dd/MM/yyyy} đã được công bố",
            $"Chào {r.Name},\n\nLịch làm việc tuần bắt đầu {schedule.WeekStartDate:dd/MM/yyyy} đã được công bố. "
            + "Vui lòng đăng nhập để xem ca của bạn.\n\nRPOM"));

        await email.SendManyAsync(messages, ct);
    }

    private sealed record Recipient(string Email, string Name);
}
