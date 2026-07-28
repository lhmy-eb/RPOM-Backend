using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.GetMySchedule;

/// <summary>
///     Staff view: own assignments from PUBLISHED schedules only — drafts/scrapped are never visible
///     to staff (§3). Optional week filter.
/// </summary>
public static class GetMySchedule
{
    public sealed record Query(DateOnly? WeekStartDate) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int AssignmentId, DateOnly WorkDate, int ShiftId, string ShiftName, int? StaffAccountId,
        int RoleId, string RoleName);

    internal sealed class Handler(IDbContext dbContext, ICurrentStaff currentStaff)
        : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query request, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;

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
                select new { a, s, sh };

            if (request.WeekStartDate is DateOnly w)
            {
                q = q.Where(x => x.s.WeekStartDate == w);
            }

            List<Response> rows = await q
                .OrderBy(x => x.a.WorkDate).ThenBy(x => x.sh.BeginTime)
                .Select(x => new Response(
                    x.a.Id, x.a.WorkDate, x.a.ShiftId, x.sh.Name, x.a.StaffAccountId, roleId, roleName))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
