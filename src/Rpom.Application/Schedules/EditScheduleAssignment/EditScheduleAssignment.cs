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

namespace Rpom.Application.Schedules.EditScheduleAssignment;

/// <summary>
///     Manager fills/clears one slot (drag-drop). Hard constraints are re-checked but only **warn** —
///     the Manager owns the decision and may override (§5). A published assignment is editable only
///     while its shift is still ≥ <c>schedule.published_edit_lead_time_hours</c> away.
/// </summary>
public static class EditScheduleAssignment
{
    /// <summary><paramref name="StaffAccountId" /> null clears the slot. <paramref name="ExpectedVersion" /> for optimistic concurrency.</summary>
    public sealed record Command(int AssignmentId, int? StaffAccountId, int ExpectedVersion) : ICommand<Response>;

    public sealed record Response(
        int AssignmentId, int? StaffAccountId, int Version, IReadOnlyList<Warning> Warnings);

    public sealed record Warning(string Code, string Severity, string Message);

    internal sealed class Handler(
        IDbContext dbContext,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            ScheduleAssignment? a = await dbContext.ScheduleAssignments
                .FirstOrDefaultAsync(x => x.Id == request.AssignmentId, ct);
            if (a is null)
            {
                return Result.Failure<Response>(ScheduleErrors.AssignmentNotFound);
            }

            Schedule schedule = await dbContext.Schedules.FirstAsync(s => s.Id == a.ScheduleId, ct);
            if (schedule.Status == ScheduleStatus.Deleted)
            {
                return Result.Failure<Response>(ScheduleErrors.NotFound);
            }

            DateTime now = clock.UtcNow;

            if (schedule.Status == ScheduleStatus.Published)
            {
                int leadHours = await config.GetIntAsync(ConfigCodes.SchedulePublishedEditLeadTimeHours, 24, ct);
                var shift = await dbContext.Shifts.FirstAsync(s => s.Id == a.ShiftId, ct);
                // WorkDate + BeginTime là ngày/giờ Việt Nam; `now` là mốc UTC. Ghép rồi dán nhãn
                // Utc là coi 07:00 giờ VN thành 07:00 UTC — hạn báo trước lệch 7 tiếng.
                DateTime shiftStart = VietnamTime.ToUtc(a.WorkDate, shift.BeginTime);
                if (shiftStart < now.AddHours(leadHours))
                {
                    return Result.Failure<Response>(ScheduleErrors.PublishedEditTooLate);
                }
            }

            var warnings = new List<Warning>();
            if (request.StaffAccountId is int staffToAssign)
            {
                warnings.AddRange(await ComputeWarningsAsync(a, staffToAssign, ct));
            }

            int? previousStaff = a.StaffAccountId;

            // Optimistic concurrency — check against client-supplied version.
            dbContext.Entry(a).Property(x => x.Version).OriginalValue = request.ExpectedVersion;
            a.StaffAccountId = request.StaffAccountId;
            a.UpdatedAt = now;

            // Editing a PUBLISHED schedule that actually changes who works the slot → notify affected staff
            // (P3 email). Raise on the tracked schedule; the outbox interceptor persists it on SaveChanges.
            if (schedule.Status == ScheduleStatus.Published && previousStaff != request.StaffAccountId)
            {
                schedule.Raise(new ScheduleAssignmentReassignedDomainEvent(
                    a.Id, previousStaff, request.StaffAccountId, schedule.WeekStartDate));
            }

            int actorId = currentStaff.StaffAccountId;
            StaffAccount actor = await dbContext.StaffAccounts.FirstAsync(x => x.Id == actorId, ct);
            dbContext.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(ScheduleAssignment),
                EntityId = a.Id,
                Action = "UPDATE",
                ActorStaffAccountId = actorId,
                ActorFullName = actor.FullName,
                Timestamp = now,
                Summary = $"Assignment {a.Id} set to staff {(request.StaffAccountId?.ToString() ?? "none")}"
            });

            try
            {
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result.Failure<Response>(ScheduleErrors.ConcurrencyConflict);
            }

            await versionService.BumpAsync(VersionScopes.Schedule, $"ScheduleAssignment.Edit(id={a.Id})", ct);
            return Result.Success(new Response(a.Id, a.StaffAccountId, a.Version, warnings));
        }

        /// <summary>
        ///     Full non-blocking constraint set (role + C1–C4 + overlap), computed against the DB state plus
        ///     this one proposed change — identical logic to <c>PreviewScheduleAssignment</c> via the shared
        ///     <see cref="AssignmentConstraintWarnings" /> helper so preview and commit stay consistent.
        /// </summary>
        private async Task<IReadOnlyList<Warning>> ComputeWarningsAsync(
            ScheduleAssignment a, int staffId, CancellationToken ct)
        {
            var staff = await dbContext.StaffAccounts
                .Where(s => s.Id == staffId)
                .Select(s => new { s.RoleId, s.IsActive, s.IsLocked })
                .FirstOrDefaultAsync(ct);
            bool staffValid = staff is { IsActive: true, IsLocked: false };
            bool roleMatches = staff is not null && staff.RoleId == a.RoleId;

            var targetShift = await dbContext.Shifts
                .Where(s => s.Id == a.ShiftId)
                .Select(s => new AssignmentConstraintWarnings.Slot(a.WorkDate, s.BeginTime, s.EndTime, s.IsNextDay))
                .FirstAsync(ct);

            List<AssignmentConstraintWarnings.Slot> otherSlots = await (
                from x in dbContext.ScheduleAssignments
                join sh in dbContext.Shifts on x.ShiftId equals sh.Id
                where x.ScheduleId == a.ScheduleId && x.StaffAccountId == staffId && x.Id != a.Id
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
