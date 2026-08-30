using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.ExpireSwapsOnWorkDate;

/// <summary>
///     Daily upkeep run at day rollover: expire every pending swap whose requester OR target assignment
///     falls on today — once a shift's own work day has arrived, the swap can no longer be usefully approved.
///     Idempotent (only touches PENDING rows), so a missed/duplicated run is safe.
/// </summary>
public static class ExpireSwapsOnWorkDate
{
    public sealed record Command : ICommand<Response>;

    public sealed record Response(int Expired);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;
            DateOnly today = VietnamTime.DateOf(now);

            List<ShiftSwapRequest> toExpire = await (
                from r in db.ShiftSwapRequests
                join ra in db.ScheduleAssignments on r.RequesterAssignmentId equals ra.Id
                join ta in db.ScheduleAssignments on r.TargetAssignmentId equals ta.Id
                where r.Status == SwapStatus.Pending
                      && (ra.WorkDate == today || ta.WorkDate == today)
                select r)
                .ToListAsync(ct);

            foreach (ShiftSwapRequest r in toExpire)
            {
                r.Status = SwapStatus.Expired;
                r.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(toExpire.Count));
        }
    }
}
