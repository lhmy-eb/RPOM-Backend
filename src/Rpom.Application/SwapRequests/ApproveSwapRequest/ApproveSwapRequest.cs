using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.ApproveSwapRequest;

/// <summary>
///     Manager approves: the two assignments exchange staff. Guarded twice — the captured versions must
///     still match (nothing changed while pending) and EF's concurrency token catches a race during save.
/// </summary>
public static class ApproveSwapRequest
{
    public sealed record Command(int Id) : ICommand;

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        IVersionService versionService) : ICommandHandler<Command>
    {
        public async Task<Result> Handle(Command request, CancellationToken ct)
        {
            ShiftSwapRequest? swap = await db.ShiftSwapRequests
                .FirstOrDefaultAsync(x => x.Id == request.Id, ct);
            if (swap is null) return Result.Failure(ShiftSwapRequestErrors.NotFound);
            if (swap.Status != SwapStatus.Pending) return Result.Failure(ShiftSwapRequestErrors.NotPending);

            ScheduleAssignment? a = await db.ScheduleAssignments
                .FirstOrDefaultAsync(x => x.Id == swap.RequesterAssignmentId, ct);
            ScheduleAssignment? b = await db.ScheduleAssignments
                .FirstOrDefaultAsync(x => x.Id == swap.TargetAssignmentId, ct);
            if (a is null || b is null) return Result.Failure(ShiftSwapRequestErrors.NotFound);

            // Change-since-request: an edit that already committed while this sat pending.
            if (a.Version != swap.RequesterAssignmentVersion || b.Version != swap.TargetAssignmentVersion)
            {
                return Result.Failure(ShiftSwapRequestErrors.AssignmentChanged);
            }

            DateTime now = clock.UtcNow;
            (a.StaffAccountId, b.StaffAccountId) = (b.StaffAccountId, a.StaffAccountId);
            a.UpdatedAt = now;
            b.UpdatedAt = now;

            swap.Status = SwapStatus.Approved;
            swap.ReviewedByStaffAccountId = currentStaff.StaffAccountId;
            swap.ReviewedAt = now;
            swap.UpdatedAt = now;
            swap.Raise(new SwapReviewedDomainEvent(swap.Id, true));

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                return Result.Failure(ShiftSwapRequestErrors.AssignmentChanged);
            }

            await versionService.BumpAsync(VersionScopes.Schedule, $"Swap.Approve(id={swap.Id})", ct);
            return Result.Success();
        }
    }
}
