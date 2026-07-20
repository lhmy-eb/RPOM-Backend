using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Scheduling.EventHandlers;

/// <summary>
///     A new swap request needs a Manager to review it — email every active manager with an address.
///     Application-assembly handler (see <see cref="SchedulePublishedEmailHandler" /> for why).
/// </summary>
public sealed class SwapRequestCreatedEmailHandler(IDbContext db, IEmailSender email)
    : DomainEventHandler<SwapRequestCreatedDomainEvent>
{
    public override async Task Handle(SwapRequestCreatedDomainEvent domainEvent, CancellationToken ct = default)
    {
        ShiftSwapRequest? swap = await db.ShiftSwapRequests
            .FirstOrDefaultAsync(r => r.Id == domainEvent.SwapRequestId, ct);
        if (swap is null)
        {
            return;
        }

        List<string> managerEmails = await (
            from st in db.StaffAccounts
            join role in db.Roles on st.RoleId equals role.Id
            where role.Code == Roles.Manager && st.IsActive && st.Email != null && st.Email != ""
            select st.Email!)
            .Distinct()
            .ToListAsync(ct);

        var messages = managerEmails.Select(e => new EmailMessage(
            e,
            "Có yêu cầu đổi ca mới cần duyệt",
            $"Yêu cầu đổi ca #{swap.Id} đang chờ duyệt (ca sớm nhất: "
            + $"{swap.EarliestShiftStartAt:dd/MM/yyyy HH:mm}). Vui lòng đăng nhập để xử lý.\n\nRPOM"));

        await email.SendManyAsync(messages, ct);
    }
}
