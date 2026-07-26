using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.RejectSwapRequest;

/// <summary>Manager rejects with an optional reason. Assignments are left untouched.</summary>
public static class RejectSwapRequest
{
    public sealed record Command(int Id, string? Note) : ICommand;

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

            DateTime now = clock.UtcNow;
            swap.Status = SwapStatus.Rejected;
            swap.ReviewedByStaffAccountId = currentStaff.StaffAccountId;
            swap.ReviewNote = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim();
            swap.ReviewedAt = now;
            swap.UpdatedAt = now;
            swap.Raise(new SwapReviewedDomainEvent(swap.Id, false));

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Swap.Reject(id={swap.Id})", ct);
            return Result.Success();
        }
    }
}
