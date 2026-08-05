using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.CreateSwapRequest;

/// <summary>
///     Staff asks to swap one of their published shifts with a same-role colleague's shift.
///     Captures both assignment versions so approval can detect edits made while pending.
/// </summary>
public static class CreateSwapRequest
{
    public sealed record Command(int RequesterAssignmentId, int TargetAssignmentId, string? Reason = null) : ICommand<Response>;

    public sealed record Response(int Id, string Status, DateTime EarliestShiftStartAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.Reason).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService,
        IConfigValueService config) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;

            ScheduleAssignment? mine = await db.ScheduleAssignments
                .FirstOrDefaultAsync(a => a.Id == request.RequesterAssignmentId, ct);
            if (mine is null) return Result.Failure<Response>(ShiftSwapRequestErrors.RequesterAssignmentNotFound);

            ScheduleAssignment? target = await db.ScheduleAssignments
                .FirstOrDefaultAsync(a => a.Id == request.TargetAssignmentId, ct);
            if (target is null) return Result.Failure<Response>(ShiftSwapRequestErrors.TargetAssignmentNotFound);

            if (mine.StaffAccountId != me) return Result.Failure<Response>(ShiftSwapRequestErrors.NotOwnAssignment);
            if (target.StaffAccountId is null || target.StaffAccountId == me)
                return Result.Failure<Response>(ShiftSwapRequestErrors.SameStaff);
            if (mine.RoleId != target.RoleId) return Result.Failure<Response>(ShiftSwapRequestErrors.RoleMismatch);

            // Both assignments must sit on a PUBLISHED schedule (drafts aren't visible to staff).
            var scheduleIds = new[] { mine.ScheduleId, target.ScheduleId }.Distinct().ToList();
            int publishedCount = await db.Schedules
                .CountAsync(s => scheduleIds.Contains(s.Id) && s.Status == ScheduleStatus.Published, ct);
            if (publishedCount != scheduleIds.Count)
                return Result.Failure<Response>(ShiftSwapRequestErrors.NotPublished);

            // Earliest shift start of the two assignments drives lead-time / escalation / expiry.
            var shiftIds = new[] { mine.ShiftId, target.ShiftId }.Distinct().ToList();
            var shiftStarts = await db.Shifts
                .Where(s => shiftIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.BeginTime, ct);
            DateTime mineStart = mine.WorkDate.ToDateTime(shiftStarts[mine.ShiftId], DateTimeKind.Utc);
            DateTime targetStart = target.WorkDate.ToDateTime(shiftStarts[target.ShiftId], DateTimeKind.Utc);
            DateTime earliest = mineStart < targetStart ? mineStart : targetStart;

            int leadHours = await config.GetIntAsync(ConfigCodes.ScheduleSwapRequestLeadTimeHours, 24, ct);
            DateTime now = clock.UtcNow;
            if (now > earliest.AddHours(-leadHours))
                return Result.Failure<Response>(ShiftSwapRequestErrors.LeadTimeTooLate);

            bool dupe = await db.ShiftSwapRequests.AnyAsync(r =>
                r.Status == SwapStatus.Pending
                && (r.RequesterAssignmentId == mine.Id || r.TargetAssignmentId == mine.Id
                    || r.RequesterAssignmentId == target.Id || r.TargetAssignmentId == target.Id), ct);
            if (dupe) return Result.Failure<Response>(ShiftSwapRequestErrors.AlreadyPending);

            var swap = new ShiftSwapRequest
            {
                RequesterStaffAccountId = me,
                RequesterAssignmentId = mine.Id,
                RequesterAssignmentVersion = mine.Version,
                TargetAssignmentId = target.Id,
                TargetStaffAccountId = target.StaffAccountId!.Value,
                TargetAssignmentVersion = target.Version,
                EarliestShiftStartAt = earliest,
                Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
                Status = SwapStatus.Pending,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.ShiftSwapRequests.Add(swap);

            // Two-phase save: Id is 0 until the first save, so raise the event only once it is real.
            await db.SaveChangesAsync(ct);
            swap.Raise(new SwapRequestCreatedDomainEvent(swap.Id));
            await db.SaveChangesAsync(ct);

            await versionService.BumpAsync(VersionScopes.Schedule, $"Swap.Create(id={swap.Id})", ct);
            return Result.Success(new Response(swap.Id, swap.Status, swap.EarliestShiftStartAt));
        }
    }
}
