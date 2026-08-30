using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Configuration;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.GetMySchedule;

/// <summary>
///     Staff view: own assignments from PUBLISHED schedules only — drafts/scrapped are never visible
///     to staff (§3). Optional week filter. Each row carries a <see cref="Response.Status" /> computed
///     from the shift's time-of-day + swap lead-time + pending swaps (never persisted) so the FE can
///     render the right chip per assignment.
/// </summary>
public static class GetMySchedule
{
    public sealed record Query(DateOnly? WeekStartDate) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int AssignmentId, DateOnly WorkDate, int ShiftId, string ShiftName, int? StaffAccountId,
        int RoleId, string RoleName, string Status);

    /// <summary>Computed per-assignment status codes the FE maps to its 5 chips.</summary>
    public static class Statuses
    {
        /// <summary>Shift already ended ("Tan ca").</summary>
        public const string OffShift = "OFF_SHIFT";

        /// <summary>Now is inside the shift window ("Đang trong ca").</summary>
        public const string InShift = "IN_SHIFT";

        /// <summary>Not started yet, past the swap lead-time — cannot create a swap request.</summary>
        public const string UpcomingLocked = "UPCOMING_LOCKED";

        /// <summary>Not started yet, still within the window to create a swap request.</summary>
        public const string UpcomingSwappable = "UPCOMING_SWAPPABLE";

        /// <summary>Not started yet, a swap request for this assignment is already pending.</summary>
        public const string UpcomingPendingSwap = "UPCOMING_PENDING_SWAP";
    }

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IConfigValueService config) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;
            DateTime now = clock.UtcNow;
            int leadHours = await config.GetIntAsync(ConfigCodes.ScheduleSwapRequestLeadTimeHours, 24, ct);

            // Current user's role (same for every row) — shown on the schedule UI.
            var myRole = await dbContext.StaffAccounts
                .Where(sa => sa.Id == me)
                .Select(sa => new { sa.RoleId, RoleName = sa.Role.Name })
                .FirstOrDefaultAsync(ct);
            int roleId = myRole?.RoleId ?? 0;
            string roleName = myRole?.RoleName ?? "";

            var q =
                from a in dbContext.ScheduleAssignments
                join s in dbContext.Schedules on a.ScheduleId equals s.Id
                join sh in dbContext.Shifts on a.ShiftId equals sh.Id
                where s.Status == ScheduleStatus.Published && a.StaffAccountId == me
                select new
                {
                    a.Id, s.WeekStartDate, a.WorkDate, a.ShiftId, ShiftName = sh.Name, a.StaffAccountId,
                    sh.BeginTime, sh.EndTime, sh.IsNextDay
                };

            if (request.WeekStartDate is DateOnly w)
            {
                q = q.Where(x => x.WeekStartDate == w);
            }

            var rows = await q
                .OrderBy(x => x.WorkDate).ThenBy(x => x.BeginTime)
                .ToListAsync(ct);

            // Assignments of mine currently tied up in a pending swap (as requester or target).
            var pendingPairs = await dbContext.ShiftSwapRequests
                .Where(r => r.Status == SwapStatus.Pending
                            && (r.RequesterStaffAccountId == me || r.TargetStaffAccountId == me))
                .Select(r => new { r.RequesterAssignmentId, r.TargetAssignmentId })
                .ToListAsync(ct);
            var pendingAssignmentIds = pendingPairs
                .SelectMany(p => new[] { p.RequesterAssignmentId, p.TargetAssignmentId })
                .ToHashSet();

            List<Response> result = rows
                .Select(x => new Response(
                    x.Id, x.WorkDate, x.ShiftId, x.ShiftName, x.StaffAccountId, roleId, roleName,
                    ComputeStatus(x.WorkDate, x.BeginTime, x.EndTime, x.IsNextDay,
                        pendingAssignmentIds.Contains(x.Id), now, leadHours)))
                .ToList();

            return Result.Success<IReadOnlyList<Response>>(result);
        }

        private static string ComputeStatus(
            DateOnly workDate, TimeOnly begin, TimeOnly end, bool isNextDay,
            bool hasPendingSwap, DateTime now, int leadHours)
        {
            // Ca làm khai bằng giờ Việt Nam, còn `now` là UTC — phải quy đổi rồi mới so,
            // không thì trạng thái ca (sắp tới / đang trong ca / đã qua) lệch 7 tiếng.
            DateTime shiftStart = VietnamTime.ToUtc(workDate, begin);
            DateTime shiftEnd = VietnamTime.ToUtc(workDate, end);
            if (isNextDay || shiftEnd <= shiftStart)
            {
                shiftEnd = shiftEnd.AddDays(1);
            }

            if (now >= shiftEnd)
            {
                return Statuses.OffShift;
            }
            if (now >= shiftStart)
            {
                return Statuses.InShift;
            }

            // Upcoming shift.
            if (hasPendingSwap)
            {
                return Statuses.UpcomingPendingSwap;
            }
            return now <= shiftStart.AddHours(-leadHours)
                ? Statuses.UpcomingSwappable
                : Statuses.UpcomingLocked;
        }
    }
}
