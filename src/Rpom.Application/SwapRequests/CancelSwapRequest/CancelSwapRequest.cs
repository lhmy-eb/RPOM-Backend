using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Scheduling;

namespace Rpom.Application.SwapRequests.CancelSwapRequest;

/// <summary>Requester withdraws their own still-pending swap request.</summary>
public static class CancelSwapRequest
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

            if (swap.RequesterStaffAccountId != currentStaff.StaffAccountId)
                return Result.Failure(ShiftSwapRequestErrors.NotRequester);

            if (swap.Status != SwapStatus.Pending)
                return Result.Failure(ShiftSwapRequestErrors.NotPending);

            DateTime now = clock.UtcNow;
            swap.Status = SwapStatus.Cancelled;
            swap.UpdatedAt = now;

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Schedule, $"Swap.Cancel(id={swap.Id})", ct);
            return Result.Success();
        }
    }
}
