using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.ListSwapCandidates;

/// <summary>
///     Given one of the current staff's own assignments, list every OTHER assignment they may swap it with,
///     with the owning staff's name — for the "pick a colleague's shift" step of creating a swap request.
///     A candidate mirrors the <see cref="CreateSwapRequest" /> guards: same role, another (assigned) staff,
///     on a PUBLISHED schedule, far enough ahead for lead-time, and not already tied up in a pending swap.
/// </summary>
public static class ListSwapCandidates
{
    public sealed record Query(int RequesterAssignmentId) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int AssignmentId,
        int ScheduleId,
        DateOnly WeekStartDate,
        DateOnly WorkDate,
        int ShiftId,
        string ShiftName,
        TimeOnly BeginTime,
        TimeOnly EndTime,
        int StaffAccountId,
        string StaffName,
        int RoleId,
        string RoleName);

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IConfigValueService config) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;

            ScheduleAssignment? mine = await db.ScheduleAssignments
                .FirstOrDefaultAsync(a => a.Id == request.RequesterAssignmentId, ct);
            if (mine is null)
            {
                return Result.Failure<IReadOnlyList<Response>>(ShiftSwapRequestErrors.RequesterAssignmentNotFound);
            }
            if (mine.StaffAccountId != me)
            {
                return Result.Failure<IReadOnlyList<Response>>(ShiftSwapRequestErrors.NotOwnAssignment);
            }

            int leadHours = await config.GetIntAsync(ConfigCodes.ScheduleSwapRequestLeadTimeHours, 24, ct);
            DateTime now = clock.UtcNow;
            DateTime cutoff = now.AddHours(leadHours);

            // The requester's own shift must itself clear the lead-time — otherwise no swap can (the earliest
            // of the two shifts drives lead-time, and this one is fixed).
            TimeOnly mineBegin = await db.Shifts
                .Where(s => s.Id == mine.ShiftId).Select(s => s.BeginTime).FirstAsync(ct);
            if (mine.WorkDate.ToDateTime(mineBegin, DateTimeKind.Utc) < cutoff)
            {
                return Result.Success<IReadOnlyList<Response>>([]);
            }

            // Assignments already locked in a pending swap (as requester or target) — mine included.
            var pendingPairs = await db.ShiftSwapRequests
                .Where(r => r.Status == SwapStatus.Pending)
                .Select(r => new { r.RequesterAssignmentId, r.TargetAssignmentId })
                .ToListAsync(ct);
            List<int> locked = pendingPairs
                .SelectMany(p => new[] { p.RequesterAssignmentId, p.TargetAssignmentId })
                .Distinct()
                .ToList();
            if (locked.Contains(mine.Id))
            {
                return Result.Success<IReadOnlyList<Response>>([]);
            }

            var rows = await (
                from a in db.ScheduleAssignments
                join s in db.Schedules on a.ScheduleId equals s.Id
                join sh in db.Shifts on a.ShiftId equals sh.Id
                join st in db.StaffAccounts on a.StaffAccountId equals st.Id
                join r in db.Roles on a.RoleId equals r.Id
                where s.Status == ScheduleStatus.Published
                      && a.RoleId == mine.RoleId
                      && a.StaffAccountId != null && a.StaffAccountId != me
                      && !locked.Contains(a.Id)
                select new
                {
                    a.Id, a.ScheduleId, s.WeekStartDate, a.WorkDate,
                    a.ShiftId, ShiftName = sh.Name, sh.BeginTime, sh.EndTime,
                    StaffAccountId = a.StaffAccountId!.Value, StaffName = st.FullName,
                    a.RoleId, RoleName = r.Name
                })
                .ToListAsync(ct);

            // Lead-time on the candidate side is evaluated in memory (DateOnly + TimeOnly → DateTime).
            List<Response> candidates = rows
                .Where(x => x.WorkDate.ToDateTime(x.BeginTime, DateTimeKind.Utc) >= cutoff)
                .OrderBy(x => x.WorkDate).ThenBy(x => x.BeginTime).ThenBy(x => x.StaffName)
                .Select(x => new Response(
                    x.Id, x.ScheduleId, x.WeekStartDate, x.WorkDate,
                    x.ShiftId, x.ShiftName, x.BeginTime, x.EndTime,
                    x.StaffAccountId, x.StaffName, x.RoleId, x.RoleName))
                .ToList();

            return Result.Success<IReadOnlyList<Response>>(candidates);
        }
    }
}
