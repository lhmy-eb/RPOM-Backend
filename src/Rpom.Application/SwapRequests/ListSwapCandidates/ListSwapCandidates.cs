using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.ListSwapCandidates;

/// <summary>
///     Given one of the current staff's own assignments, list every OTHER assignment they may swap it with,
///     with the owning staff's name — for the "pick a colleague's shift" step of creating a swap request.
///     A candidate mirrors the <see cref="CreateSwapRequest" /> guards: same role, another (assigned) staff,
///     on a PUBLISHED schedule, far enough ahead for lead-time, not already tied up in a pending swap, and
///     not a real time clash for either side (requester already working the candidate's slot, or the
///     candidate's staff already working the requester's slot) — matching CreateSwapRequest's overlap block.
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
            var mineShift = await db.Shifts
                .Where(s => s.Id == mine.ShiftId)
                .Select(s => new { s.BeginTime, s.EndTime, s.IsNextDay })
                .FirstAsync(ct);
            if (VietnamTime.ToUtc(mine.WorkDate, mineShift.BeginTime) < cutoff)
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
                    a.ShiftId, ShiftName = sh.Name, sh.BeginTime, sh.EndTime, sh.IsNextDay,
                    StaffAccountId = a.StaffAccountId!.Value, StaffName = st.FullName,
                    a.RoleId, RoleName = r.Name
                })
                .ToListAsync(ct);

            // Lead-time on the candidate side is evaluated in memory (DateOnly + TimeOnly → DateTime).
            var afterLeadTime = rows
                .Where(x => VietnamTime.ToUtc(x.WorkDate, x.BeginTime) >= cutoff)
                .ToList();
            if (afterLeadTime.Count == 0)
            {
                return Result.Success<IReadOnlyList<Response>>([]);
            }

            var noPolicy = new AssignmentConstraintWarnings.Policy(int.MaxValue, decimal.MaxValue, int.MaxValue, 0);

            // Requester's OTHER assignments (any published week) — a candidate whose slot overlaps one of
            // these would double-book ME if I swapped into it, mirroring CreateSwapRequest's requester check.
            List<AssignmentConstraintWarnings.Slot> myOtherSlots = await (
                from a in db.ScheduleAssignments
                join s in db.Schedules on a.ScheduleId equals s.Id
                join sh in db.Shifts on a.ShiftId equals sh.Id
                where a.StaffAccountId == me && a.Id != mine.Id && s.Status == ScheduleStatus.Published
                select new AssignmentConstraintWarnings.Slot(a.WorkDate, sh.BeginTime, sh.EndTime, sh.IsNextDay))
                .ToListAsync(ct);

            var afterSelfOverlap = afterLeadTime
                .Where(x => !AssignmentConstraintWarnings
                    .Evaluate(
                        true, true,
                        new AssignmentConstraintWarnings.Slot(x.WorkDate, x.BeginTime, x.EndTime, x.IsNextDay),
                        myOtherSlots, noPolicy)
                    .Any(w => w.Code == "SHIFT_OVERLAP"))
                .ToList();
            if (afterSelfOverlap.Count == 0)
            {
                return Result.Success<IReadOnlyList<Response>>([]);
            }

            // Each remaining candidate's own OTHER assignments (any published week) — if one overlaps MY
            // slot, that candidate staff would be double-booked after the swap, mirroring the target check.
            var candidateStaffIds = afterSelfOverlap.Select(x => x.StaffAccountId).Distinct().ToList();
            var candidateStaffSlots = await (
                from a in db.ScheduleAssignments
                join s in db.Schedules on a.ScheduleId equals s.Id
                join sh in db.Shifts on a.ShiftId equals sh.Id
                where candidateStaffIds.Contains(a.StaffAccountId!.Value) && s.Status == ScheduleStatus.Published
                select new { a.Id, StaffAccountId = a.StaffAccountId!.Value, a.WorkDate, sh.BeginTime, sh.EndTime, sh.IsNextDay })
                .ToListAsync(ct);
            var slotsByStaff = candidateStaffSlots
                .GroupBy(x => x.StaffAccountId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var mineSlot = new AssignmentConstraintWarnings.Slot(
                mine.WorkDate, mineShift.BeginTime, mineShift.EndTime, mineShift.IsNextDay);

            List<Response> candidates = afterSelfOverlap
                .Where(x =>
                {
                    var otherSlots = slotsByStaff[x.StaffAccountId]
                        .Where(s => s.Id != x.Id)
                        .Select(s => new AssignmentConstraintWarnings.Slot(s.WorkDate, s.BeginTime, s.EndTime, s.IsNextDay))
                        .ToList();
                    return !AssignmentConstraintWarnings
                        .Evaluate(true, true, mineSlot, otherSlots, noPolicy)
                        .Any(w => w.Code == "SHIFT_OVERLAP");
                })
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
