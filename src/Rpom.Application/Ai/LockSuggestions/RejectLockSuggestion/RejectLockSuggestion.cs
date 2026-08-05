using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.LockSuggestions.RejectLockSuggestion;

/// <summary>
///     Staff rejects a READY lock-suggestion outright — no lock action taken, every line marked
///     not-approved. Same not-found/status/expiry guards as <see cref="Rpom.Application.Ai.LockSuggestions.ApproveLockSuggestion.ApproveLockSuggestion"/>.
/// </summary>
public static class RejectLockSuggestion
{
    public sealed record Command(long SuggestionId) : ICommand<Response>;

    public sealed record Response(long SuggestionId);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command cmd, CancellationToken ct)
        {
            var suggestion = await db.LockSuggestions.Include(s => s.Items)
                .FirstOrDefaultAsync(s => s.Id == cmd.SuggestionId, ct);
            if (suggestion is null) return Result.Failure<Response>(LockSuggestionErrors.NotFound);
            if (suggestion.Status != LockSuggestionStatus.Ready)
                return Result.Failure<Response>(LockSuggestionErrors.NotReady);

            DateTime now = clock.UtcNow;
            if (suggestion.ExpiresAt <= now) return Result.Failure<Response>(LockSuggestionErrors.Expired);

            foreach (var item in suggestion.Items) item.IsApproved = false;

            suggestion.Status = LockSuggestionStatus.Rejected;
            suggestion.ReviewedAt = now;
            suggestion.ReviewedByStaffId = currentStaff.StaffAccountId;

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(suggestion.Id));
        }
    }
}
