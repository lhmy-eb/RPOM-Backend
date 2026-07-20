using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Scheduling.EventHandlers;

/// <summary>
///     A new swap request notifies three parties: every active Manager (to review), plus the requester and
///     target staff (so both know it was raised). Distinct recipients with a non-empty email.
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

        // Managers (to review) + the two staff involved (requester + target).
        List<string> emails = await (
            from st in db.StaffAccounts
            join role in db.Roles on st.RoleId equals role.Id
            where st.Email != null && st.Email != ""
                  && ((role.Code == Roles.Manager && st.IsActive)
                      || st.Id == swap.RequesterStaffAccountId
                      || st.Id == swap.TargetStaffAccountId)
            select st.Email!)
            .Distinct()
            .ToListAsync(ct);

        var messages = emails.Select(e => new EmailMessage(
            e,
            "Có yêu cầu đổi ca mới",
            $"Yêu cầu đổi ca #{swap.Id} đã được tạo và đang chờ quản lý duyệt (ca sớm nhất: "
            + $"{swap.EarliestShiftStartAt:dd/MM/yyyy HH:mm}). Vui lòng đăng nhập để theo dõi.\n\nRPOM"));

        await email.SendManyAsync(messages, ct);
    }
}
