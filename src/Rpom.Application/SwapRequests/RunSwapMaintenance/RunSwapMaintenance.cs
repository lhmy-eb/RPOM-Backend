using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Access;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.RunSwapMaintenance;

/// <summary>
///     Background upkeep for pending swaps: (a) email a reminder once when a request nears its earliest
///     shift, (b) expire requests whose earliest shift has arrived. Escalation mail is sent directly here
///     (no user transaction to ride) and guarded by <c>EscalationEmailSentAt</c> so it goes out once.
/// </summary>
public static class RunSwapMaintenance
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(int Escalated, int Expired);

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        IConfigValueService config,
        IEmailSender email) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;
            int escalationHours = await config.GetIntAsync(ConfigCodes.ScheduleSwapEscalationLeadTimeHours, 24, ct);
            DateTime escalateBefore = now.AddHours(escalationHours);

            // 1. Escalate: pending, inside the window, not yet emailed.
            List<ShiftSwapRequest> toEscalate = await db.ShiftSwapRequests
                .Where(r => r.Status == SwapStatus.Pending
                            && r.EscalationEmailSentAt == null
                            && r.EarliestShiftStartAt > now
                            && r.EarliestShiftStartAt <= escalateBefore)
                .ToListAsync(ct);

            foreach (ShiftSwapRequest r in toEscalate)
            {
                await SendEscalationAsync(r, ct);
                r.EscalationEmailSentAt = now;
                r.UpdatedAt = now;
            }

            // 2. Expire: pending whose earliest shift has arrived/passed.
            List<ShiftSwapRequest> toExpire = await db.ShiftSwapRequests
                .Where(r => r.Status == SwapStatus.Pending && r.EarliestShiftStartAt <= now)
                .ToListAsync(ct);

            foreach (ShiftSwapRequest r in toExpire)
            {
                r.Status = SwapStatus.Expired;
                r.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(toEscalate.Count, toExpire.Count));
        }

        private async Task SendEscalationAsync(ShiftSwapRequest r, CancellationToken ct)
        {
            // Recipients: managers + requester + target (those with an email address).
            List<string> emails = await (
                from st in db.StaffAccounts
                join role in db.Roles on st.RoleId equals role.Id
                where st.Email != null && st.Email != ""
                      && (role.Code == Roles.Manager
                          || st.Id == r.RequesterStaffAccountId
                          || st.Id == r.TargetStaffAccountId)
                select st.Email!)
                .Distinct()
                .ToListAsync(ct);

            var messages = emails.Select(e => new EmailMessage(
                e,
                "Yêu cầu đổi ca sắp hết hạn",
                $"Yêu cầu đổi ca #{r.Id} sẽ hết hạn lúc {r.EarliestShiftStartAt:dd/MM/yyyy HH:mm} "
                + "nếu chưa được duyệt. Vui lòng xử lý."));

            await email.SendManyAsync(messages, ct);
        }
    }
}
