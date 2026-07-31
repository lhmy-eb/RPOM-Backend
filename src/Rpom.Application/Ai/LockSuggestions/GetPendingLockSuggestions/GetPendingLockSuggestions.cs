using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.LockSuggestions.GetPendingLockSuggestions;

/// <summary>
///     KDS list of lock-suggestions awaiting staff review — READY and not yet expired, newest first.
///     Carries both sides of the recommendation (<c>InOrRecommendation</c> vs <c>InLlmRecommendation</c>,
///     header OR-gain vs LLM-gain/verdict) so the KDS can highlight when the LLM diverged from the pure
///     OR baseline. Item/ingredient names are joined in so the KDS needs no second call.
/// </summary>
public static class GetPendingLockSuggestions
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Suggestion> Suggestions);

    public sealed record Suggestion(
        long Id,
        DateTime HorizonUntil,
        string HorizonBasis,
        decimal OrProjectedGain,
        string? LlmVerdict,
        decimal? LlmProjectedGain,
        string? LlmReasoning,
        bool IsBelowOrBaseline,
        DateTime CreatedAt,
        DateTime ExpiresAt,
        IReadOnlyList<IngredientLine> Ingredients,
        IReadOnlyList<ItemLine> Items);

    public sealed record IngredientLine(
        int IngredientId,
        string Code,
        string Name,
        decimal UsableQty,
        decimal RequiredQty,
        decimal ShortfallQty);

    public sealed record ItemLine(
        int ItemId,
        string Code,
        string Name,
        int PrimaryIngredientId,
        string PrimaryIngredientName,
        decimal ValueDensity,
        decimal ProjectedConsumption,
        decimal RevenueShare,
        bool InOrRecommendation,
        bool InLlmRecommendation,
        string? AiReason);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query query, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;

            var suggestions = await db.LockSuggestions.AsNoTracking()
                .Where(s => s.Status == LockSuggestionStatus.Ready && s.ExpiresAt > now)
                .OrderByDescending(s => s.CreatedAt)
                .Select(s => new
                {
                    s.Id,
                    s.HorizonUntil,
                    s.HorizonBasis,
                    s.OrProjectedGain,
                    s.LlmVerdict,
                    s.LlmProjectedGain,
                    s.LlmReasoning,
                    s.IsBelowOrBaseline,
                    s.CreatedAt,
                    s.ExpiresAt,
                    Ingredients = s.Ingredients.Select(i => new
                    {
                        i.IngredientId,
                        i.Ingredient.Code,
                        i.Ingredient.Name,
                        i.UsableQty,
                        i.RequiredQty,
                        i.ShortfallQty,
                    }).ToList(),
                    Items = s.Items.OrderBy(i => i.SortOrder).Select(i => new
                    {
                        i.ItemId,
                        i.Item.Code,
                        i.Item.Name,
                        i.PrimaryIngredientId,
                        PrimaryIngredientName = i.PrimaryIngredient.Name,
                        i.ValueDensity,
                        i.ProjectedConsumption,
                        i.RevenueShare,
                        i.InOrRecommendation,
                        i.InLlmRecommendation,
                        i.AiReason,
                    }).ToList(),
                })
                .ToListAsync(ct);

            var result = suggestions.Select(s => new Suggestion(
                s.Id, s.HorizonUntil, s.HorizonBasis, s.OrProjectedGain,
                s.LlmVerdict, s.LlmProjectedGain, s.LlmReasoning, s.IsBelowOrBaseline,
                s.CreatedAt, s.ExpiresAt,
                s.Ingredients.Select(i => new IngredientLine(
                    i.IngredientId, i.Code, i.Name, i.UsableQty, i.RequiredQty, i.ShortfallQty)).ToList(),
                s.Items.Select(i => new ItemLine(
                    i.ItemId, i.Code, i.Name, i.PrimaryIngredientId, i.PrimaryIngredientName,
                    i.ValueDensity, i.ProjectedConsumption, i.RevenueShare,
                    i.InOrRecommendation, i.InLlmRecommendation, i.AiReason)).ToList()
            )).ToList();

            return Result.Success(new Response(result));
        }
    }
}
