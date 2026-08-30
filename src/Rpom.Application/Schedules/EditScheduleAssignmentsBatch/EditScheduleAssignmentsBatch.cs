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

namespace Rpom.Application.Schedules.EditScheduleAssignmentsBatch;

/// <summary>
///     Applies MANY slot edits (fill/clear) of ONE schedule in a single transaction — for the "stage many
///     drag-drops, then Save once" flow. All-or-nothing: any not-found / cross-schedule / published-too-late
///     / stale-version aborts the whole batch (nothing persisted). Constraint violations stay non-blocking
///     WARNINGS, computed after applying every edit in the batch (so cumulative "over weekly hours" is correct).
/// </summary>
public static class EditScheduleAssignmentsBatch
{
    public sealed record Command(int ScheduleId, IReadOnlyList<Item> Items) : ICommand<Response>;

    /// <summary><paramref name="StaffAccountId" /> null clears the slot. <paramref name="ExpectedVersion" /> = optimistic token.</summary>
    public sealed record Item(int AssignmentId, int? StaffAccountId, int ExpectedVersion);

    public sealed record Response(IReadOnlyList<ItemResult> Results);

    public sealed record ItemResult(int AssignmentId, int? StaffAccountId, int Version, IReadOnlyList<Warning> Warnings);

    public sealed record Warning(string Code, string Severity, string Message);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.ScheduleId).GreaterThan(0);
            RuleFor(x => x.Items).NotEmpty();
            RuleForEach(x => x.Items).ChildRules(i =>
            {
                i.RuleFor(y => y.AssignmentId).GreaterThan(0);
                i.RuleFor(y => y.ExpectedVersion).GreaterThanOrEqualTo(0);
            });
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
            if (request.Items.GroupBy(i => i.AssignmentId).Any(g => g.Count() > 1))
            {
                return Result.Failure<Response>(ScheduleErrors.DuplicateBatchAssignment);
            }

            Schedule? schedule = await dbContext.Schedules.FirstOrDefaultAsync(s => s.Id == request.ScheduleId, ct);
            if (schedule is null || schedule.Status == ScheduleStatus.Deleted)
            {
                return Result.Failure<Response>(ScheduleErrors.NotFound);
            }

            var itemIds = request.Items.Select(i => i.AssignmentId).ToList();
            List<ScheduleAssignment> targets = await dbContext.ScheduleAssignments
                .Where(a => itemIds.Contains(a.Id))
                .ToListAsync(ct);
            if (targets.Count != itemIds.Count || targets.Any(a => a.ScheduleId != schedule.Id))
            {
                return Result.Failure<Response>(ScheduleErrors.AssignmentNotFound);
            }
            var targetById = targets.ToDictionary(a => a.Id);

            DateTime now = clock.UtcNow;

            // Every assignment of the schedule (with shift timing) → the cumulative post-batch picture.
            var allSlots = await (
                from a in dbContext.ScheduleAssignments
                join sh in dbContext.Shifts on a.ShiftId equals sh.Id
                where a.ScheduleId == schedule.Id
                select new SlotRow(
                    a.Id, a.WorkDate, a.RoleId, a.StaffAccountId,
                    sh.BeginTime, sh.EndTime, sh.IsNextDay))
                .ToListAsync(ct);
            var slotById = allSlots.ToDictionary(s => s.AssignmentId);

            // Published slots may only be edited while ≥ lead-time away — abort the batch if any is too late.
            if (schedule.Status == ScheduleStatus.Published)
            {
                int leadHours = await config.GetIntAsync(ConfigCodes.SchedulePublishedEditLeadTimeHours, 24, ct);
                foreach (Item item in request.Items)
                {
                    SlotRow slot = slotById[item.AssignmentId];
                    // Ngày/giờ Việt Nam đổi về mốc UTC trước khi so với `now`.
                    if (VietnamTime.ToUtc(slot.WorkDate, slot.BeginTime) < now.AddHours(leadHours))
                    {
                        return Result.Failure<Response>(ScheduleErrors.PublishedEditTooLate);
                    }
                }
            }

            // Post-batch staff per assignment (DB overridden by this batch's edits) → cumulative warnings.
            var postStaffByAssignment = allSlots.ToDictionary(
                s => s.AssignmentId,
                s => targetById.TryGetValue(s.AssignmentId, out ScheduleAssignment? edited)
                    ? request.Items.First(i => i.AssignmentId == s.AssignmentId).StaffAccountId
                    : s.StaffAccountId);

            var staffToLoad = request.Items
                .Where(i => i.StaffAccountId is not null)
                .Select(i => i.StaffAccountId!.Value).Distinct().ToList();
            var staffInfo = staffToLoad.Count == 0
                ? new Dictionary<int, (int RoleId, bool Valid)>()
                : (await dbContext.StaffAccounts
                        .Where(s => staffToLoad.Contains(s.Id))
                        .Select(s => new { s.Id, s.RoleId, s.IsActive, s.IsLocked }).ToListAsync(ct))
                    .ToDictionary(s => s.Id, s => (s.RoleId, s is { IsActive: true, IsLocked: false }));

            var policy = new AssignmentConstraintWarnings.Policy(
                await config.GetIntAsync(ConfigCodes.ScheduleMaxShiftsPerDay, 1, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxHoursPerWeek, 48, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, 6, ct),
                await config.GetIntAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, 12, ct));

            int actorId = currentStaff.StaffAccountId;
            StaffAccount actor = await dbContext.StaffAccounts.FirstAsync(x => x.Id == actorId, ct);

            var warningsByAssignment = new Dictionary<int, List<Warning>>();
            foreach (Item item in request.Items)
            {
                ScheduleAssignment a = targetById[item.AssignmentId];
                int? previousStaff = a.StaffAccountId;

                // Warnings BEFORE mutating (cumulative picture already reflects the batch via postStaffByAssignment).
                List<Warning> warnings = [];
                if (item.StaffAccountId is int staffId)
                {
                    warnings = ComputeWarnings(item.AssignmentId, staffId, slotById, postStaffByAssignment, staffInfo, policy);
                }
                warningsByAssignment[item.AssignmentId] = warnings;

                dbContext.Entry(a).Property(x => x.Version).OriginalValue = item.ExpectedVersion;
                a.StaffAccountId = item.StaffAccountId;
                a.UpdatedAt = now;

                if (schedule.Status == ScheduleStatus.Published && previousStaff != item.StaffAccountId)
                {
                    schedule.Raise(new ScheduleAssignmentReassignedDomainEvent(
                        a.Id, previousStaff, item.StaffAccountId, schedule.WeekStartDate));
                }

                dbContext.AuditLogs.Add(new AuditLog
                {
                    EntityType = nameof(ScheduleAssignment),
                    EntityId = a.Id,
                    Action = "UPDATE",
                    ActorStaffAccountId = actorId,
                    ActorFullName = actor.FullName,
                    Timestamp = now,
                    Summary = $"Assignment {a.Id} set to staff {(item.StaffAccountId?.ToString() ?? "none")} (batch)"
                });
            }

            try
            {
                // Single SaveChanges = one transaction: a stale Version on ANY row rolls back the whole batch.
                await dbContext.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result.Failure<Response>(ScheduleErrors.ConcurrencyConflict);
            }

            await versionService.BumpAsync(VersionScopes.Schedule, $"ScheduleAssignment.BatchEdit(schedule={schedule.Id})", ct);

            var results = request.Items
                .Select(i =>
                {
                    ScheduleAssignment a = targetById[i.AssignmentId];
                    return new ItemResult(a.Id, a.StaffAccountId, a.Version, warningsByAssignment[i.AssignmentId]);
                })
                .ToList();
            return Result.Success(new Response(results));
        }

        private static List<Warning> ComputeWarnings(
            int assignmentId, int staffId,
            IReadOnlyDictionary<int, SlotRow> slotById,
            IReadOnlyDictionary<int, int?> postStaffByAssignment,
            IReadOnlyDictionary<int, (int RoleId, bool Valid)> staffInfo,
            AssignmentConstraintWarnings.Policy policy)
        {
            SlotRow target = slotById[assignmentId];
            (int roleId, bool valid) = staffInfo.GetValueOrDefault(staffId, (0, false));

            var targetSlot = new AssignmentConstraintWarnings.Slot(
                target.WorkDate, target.BeginTime, target.EndTime, target.IsNextDay);

            // The staff's OTHER slots after applying the whole batch.
            List<AssignmentConstraintWarnings.Slot> otherSlots = postStaffByAssignment
                .Where(kv => kv.Value == staffId && kv.Key != assignmentId)
                .Select(kv => slotById[kv.Key])
                .Select(s => new AssignmentConstraintWarnings.Slot(s.WorkDate, s.BeginTime, s.EndTime, s.IsNextDay))
                .ToList();

            return AssignmentConstraintWarnings
                .Evaluate(valid, valid && roleId == target.RoleId, targetSlot, otherSlots, policy)
                .Select(w => new Warning(w.Code, w.Severity, w.Message))
                .ToList();
        }

        private sealed record SlotRow(
            int AssignmentId, DateOnly WorkDate, int RoleId, int? StaffAccountId,
            TimeOnly BeginTime, TimeOnly EndTime, bool IsNextDay);
    }
}
