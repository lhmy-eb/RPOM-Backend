using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.PreviewScheduleAssignment;

/// <summary>
///     Dry-run for "assign this staff to this slot" — returns the non-blocking warnings the Manager would
///     see (over max weekly hours, min rest, role mismatch, …) WITHOUT touching the database, so the UI can
///     surface them before committing the edit. Mirrors the constraints of <c>EditScheduleAssignment</c>.
/// </summary>
public static class PreviewScheduleAssignment
{
    /// <summary><paramref name="StaffAccountId" /> null = previewing a cleared slot (no warnings).</summary>
    public sealed record Query(int AssignmentId, int? StaffAccountId) : IQuery<Response>;

    public sealed record Response(bool HasWarnings, IReadOnlyList<Warning> Warnings);

    public sealed record Warning(string Code, string Severity, string Message);

    internal sealed class Handler(IDbContext db, IConfigValueService config) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            ScheduleAssignment? a = await db.ScheduleAssignments
                .FirstOrDefaultAsync(x => x.Id == request.AssignmentId, ct);
            if (a is null)
            {
                return Result.Failure<Response>(ScheduleErrors.AssignmentNotFound);
            }

            string scheduleStatus = await db.Schedules
                .Where(s => s.Id == a.ScheduleId).Select(s => s.Status).FirstAsync(ct);
            if (scheduleStatus == ScheduleStatus.Deleted)
            {
                return Result.Failure<Response>(ScheduleErrors.NotFound);
            }

            // Clearing a slot never warns.
            if (request.StaffAccountId is not int staffId)
            {
                return Result.Success(new Response(false, []));
            }

            var staff = await db.StaffAccounts
                .Where(s => s.Id == staffId)
                .Select(s => new { s.RoleId, s.IsActive, s.IsLocked })
                .FirstOrDefaultAsync(ct);
            bool staffValid = staff is { IsActive: true, IsLocked: false };
            bool roleMatches = staff is not null && staff.RoleId == a.RoleId;

            var targetShift = await db.Shifts
                .Where(s => s.Id == a.ShiftId)
                .Select(s => new AssignmentConstraintWarnings.Slot(a.WorkDate, s.BeginTime, s.EndTime, s.IsNextDay))
                .FirstAsync(ct);

            // The staff's OTHER assignments in the same schedule week (exclude the slot being previewed).
            List<AssignmentConstraintWarnings.Slot> otherSlots = await (
                from x in db.ScheduleAssignments
                join sh in db.Shifts on x.ShiftId equals sh.Id
                where x.ScheduleId == a.ScheduleId && x.StaffAccountId == staffId && x.Id != a.Id
                select new AssignmentConstraintWarnings.Slot(x.WorkDate, sh.BeginTime, sh.EndTime, sh.IsNextDay))
                .ToListAsync(ct);

            var policy = new AssignmentConstraintWarnings.Policy(
                await config.GetIntAsync(ConfigCodes.ScheduleMaxShiftsPerDay, 1, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxHoursPerWeek, 48, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, 6, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, 12, ct));

            IReadOnlyList<AssignmentConstraintWarnings.Warning> raw =
                AssignmentConstraintWarnings.Evaluate(staffValid, roleMatches, targetShift, otherSlots, policy);

            List<Warning> warnings = raw
                .Select(w => new Warning(w.Code, w.Severity, w.Message))
                .ToList();

            return Result.Success(new Response(warnings.Count > 0, warnings));
        }
    }
}
