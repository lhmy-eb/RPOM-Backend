using MediatR;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Kitchen.LockItemArea;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.LockSuggestions.ApproveLockSuggestion;

/// <summary>
///     Staff approves a READY lock-suggestion (all lines, or a subset via <c>ItemIds</c>). Every approved
///     line goes through <see cref="LockItemArea"/> via MediatR — this handler NEVER writes ItemAreaLock
///     directly. A dish already off-sale from an ingredient lock (Item.LockedByIngredient) still counts as
///     success: the goal (no more selling it) is already met, so the line is marked approved and annotated
///     rather than treated as a failure. Any other LockItemArea failure aborts the whole batch (transaction
///     rolls back — no partial approval).
/// </summary>
public static class ApproveLockSuggestion
{
    /// <summary>ItemIds null/empty = approve every line the LLM recommended (InLlmRecommendation).</summary>
    public sealed record Command(long SuggestionId, IReadOnlyList<int>? ItemIds) : ICommand<Response>;

    public sealed record Response(long SuggestionId, IReadOnlyList<LineResult> Lines);

    /// <summary>Outcome ∈ LOCKED | ALREADY_INGREDIENT_LOCKED.</summary>
    public sealed record LineResult(int ItemId, string Outcome);

    internal sealed class Handler(
        IDbContext db, ISender sender, ICurrentStaff currentStaff, IDateTimeProvider clock)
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

            var wanted = cmd.ItemIds is { Count: > 0 }
                ? suggestion.Items.Where(i => cmd.ItemIds.Contains(i.ItemId)).ToList()
                : suggestion.Items.Where(i => i.InLlmRecommendation).ToList();

            var lines = new List<LineResult>();
            foreach (var item in wanted)
            {
                Result<LockItemArea.Response> r = await sender.Send(new LockItemArea.Command(
                    ItemId: item.ItemId,
                    AreaIds: null,
                    AllServingAreas: true,
                    LockContainingSetMenus: true, // the set consumes the same scarce ingredient
                    Note: $"AI: {item.AiReason ?? "gợi ý khoá do thiếu nguyên liệu"}"), ct);

                if (r.IsSuccess)
                {
                    item.IsApproved = true;
                    lines.Add(new LineResult(item.ItemId, "LOCKED"));
                }
                else if (r.Error.Code == "Item.LockedByIngredient")
                {
                    // Already off sale for the same root cause — the goal is met (spec §3.1).
                    item.IsApproved = true;
                    item.AiReason = (item.AiReason is null ? "" : item.AiReason + " — ") + "đã khoá sẵn do nguyên liệu";
                    lines.Add(new LineResult(item.ItemId, "ALREADY_INGREDIENT_LOCKED"));
                }
                else
                {
                    return Result.Failure<Response>(r.Error); // any other failure aborts (transaction rolls back)
                }
            }

            foreach (var item in suggestion.Items.Except(wanted)) item.IsApproved = false;

            suggestion.Status = LockSuggestionStatus.Approved;
            suggestion.ReviewedAt = now;
            suggestion.ReviewedByStaffId = currentStaff.StaffAccountId;

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(suggestion.Id, lines));
        }
    }
}
