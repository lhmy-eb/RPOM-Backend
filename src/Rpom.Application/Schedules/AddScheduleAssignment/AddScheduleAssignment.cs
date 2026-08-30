using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.Schedules.AddScheduleAssignment;

/// <summary>
///     Adds one assignment slot (optionally pre-filled). Template required-count is only a generate hint —
///     Managers may add slots beyond that when saving schedule edits.
/// </summary>
public static class AddScheduleAssignment
{
    public sealed record Command(
        int ScheduleId,
        DateOnly WorkDate,
        int ShiftId,
        int RoleId,
        int? StaffAccountId) : ICommand<Response>;

    public sealed record Response(
        int AssignmentId, int? StaffAccountId, int Version, IReadOnlyList<Warning> Warnings);

    public sealed record Warning(string Code, string Severity, string Message);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ScheduleId).GreaterThan(0);
            RuleFor(x => x.ShiftId).GreaterThan(0);
            RuleFor(x => x.RoleId).GreaterThan(0);
        }
    }

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Schedule? schedule = await dbContext.Schedules
                .FirstOrDefaultAsync(s => s.Id == request.ScheduleId, ct);
            if (schedule is null || schedule.Status == ScheduleStatus.Deleted)
            {
                return Result.Failure<Response>(ScheduleErrors.NotFound);
            }

            DateOnly weekEnd = schedule.WeekStartDate.AddDays(6);
            if (request.WorkDate < schedule.WeekStartDate || request.WorkDate > weekEnd)
            {
                return Result.Failure<Response>(ScheduleErrors.WorkDateOutOfWeek);
            }

            bool shiftOk = await dbContext.Shifts.AnyAsync(s => s.Id == request.ShiftId, ct);
            if (!shiftOk)
            {
                return Result.Failure<Response>(ScheduleErrors.InvalidShift);
            }

            bool roleOk = await dbContext.Roles.AnyAsync(r => r.Id == request.RoleId, ct);
            if (!roleOk)
            {
                return Result.Failure<Response>(ScheduleErrors.InvalidRole);
            }

            DateTime now = clock.UtcNow;

            if (schedule.Status == ScheduleStatus.Published)
            {
                int leadHours = await config.GetIntAsync(ConfigCodes.SchedulePublishedEditLeadTimeHours, 24, ct);
                var shift = await dbContext.Shifts.FirstAsync(s => s.Id == request.ShiftId, ct);
                // WorkDate + BeginTime là ngày/giờ Việt Nam; `now` là mốc UTC. Ghép rồi dán nhãn
                // Utc là coi 07:00 giờ VN thành 07:00 UTC — hạn báo trước lệch 7 tiếng.
                DateTime shiftStart = VietnamTime.ToUtc(request.WorkDate, shift.BeginTime);
                if (shiftStart < now.AddHours(leadHours))
                {
                    return Result.Failure<Response>(ScheduleErrors.PublishedEditTooLate);
                }
            }

            var warnings = new List<Warning>();
            if (request.StaffAccountId is int staffToAssign)
            {
                warnings.AddRange(await ComputeWarningsAsync(
                    request.ScheduleId, request.WorkDate, request.ShiftId, request.RoleId,
                    staffToAssign, ct));
            }

            var assignment = new ScheduleAssignment
            {
                ScheduleId = schedule.Id,
                WorkDate = request.WorkDate,
                ShiftId = request.ShiftId,
                RoleId = request.RoleId,
                StaffAccountId = request.StaffAccountId,
                CreatedAt = now,
                UpdatedAt = now
            };
            dbContext.ScheduleAssignments.Add(assignment);

            int actorId = currentStaff.StaffAccountId;
            StaffAccount actor = await dbContext.StaffAccounts.FirstAsync(x => x.Id == actorId, ct);
            await dbContext.SaveChangesAsync(ct);

            if (schedule.Status == ScheduleStatus.Published && request.StaffAccountId is not null)
            {
                schedule.Raise(new ScheduleAssignmentReassignedDomainEvent(
                    assignment.Id, null, request.StaffAccountId, schedule.WeekStartDate));
            }

            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(ScheduleAssignment),
                EntityId = assignment.Id,
                Action = "CREATE",
                ActorStaffAccountId = actorId,
                ActorFullName = actor.FullName,
                Timestamp = now,
                Summary = $"Assignment {assignment.Id} created"
                    + $" (date={request.WorkDate:yyyy-MM-dd}, shift={request.ShiftId}, role={request.RoleId},"
                    + $" staff={(request.StaffAccountId?.ToString() ?? "none")})"
            });
            await dbContext.SaveChangesAsync(ct);

            await versionService.BumpAsync(VersionScopes.Schedule, $"ScheduleAssignment.Add(id={assignment.Id})", ct);
            return Result.Success(new Response(assignment.Id, assignment.StaffAccountId, assignment.Version, warnings));
        }

        private async Task<IReadOnlyList<Warning>> ComputeWarningsAsync(
            int scheduleId,
            DateOnly workDate,
            int shiftId,
            int roleId,
            int staffId,
            CancellationToken ct)
        {
            var staff = await dbContext.StaffAccounts
                .Where(s => s.Id == staffId)
                .Select(s => new { s.RoleId, s.IsActive, s.IsLocked })
                .FirstOrDefaultAsync(ct);
            bool staffValid = staff is { IsActive: true, IsLocked: false };
            bool roleMatches = staff is not null && staff.RoleId == roleId;

            var targetShift = await dbContext.Shifts
                .Where(s => s.Id == shiftId)
                .Select(s => new AssignmentConstraintWarnings.Slot(workDate, s.BeginTime, s.EndTime, s.IsNextDay))
                .FirstAsync(ct);

            List<AssignmentConstraintWarnings.Slot> otherSlots = await (
                from x in dbContext.ScheduleAssignments
                join sh in dbContext.Shifts on x.ShiftId equals sh.Id
                where x.ScheduleId == scheduleId && x.StaffAccountId == staffId
                select new AssignmentConstraintWarnings.Slot(x.WorkDate, sh.BeginTime, sh.EndTime, sh.IsNextDay))
                .ToListAsync(ct);

            var policy = new AssignmentConstraintWarnings.Policy(
                await config.GetIntAsync(ConfigCodes.ScheduleMaxShiftsPerDay, 1, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxHoursPerWeek, 48, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, 6, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, 12, ct));

            return AssignmentConstraintWarnings
                .Evaluate(staffValid, roleMatches, targetShift, otherSlots, policy)
                .Select(w => new Warning(w.Code, w.Severity, w.Message))
                .ToList();
        }
    }
}
