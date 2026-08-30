using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Ai.LockSuggestions.Engine;
using Rpom.Application.Configuration;
using Rpom.Application.Common;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline;

/// <summary>
///     The OR→LLM pipeline (spec §3). Gate 0 enabled → OR cheap part → Gate 1 dedup/supersede →
///     OR expensive part → Gate 2 gain → LLM advisor → safety valve → persist READY suggestion.
///     Called by the Quartz job and by POST run-now. Force=true skips the interval self-gate only
///     (run-now must work whenever an operator asks); gates 0-2 always apply.
/// </summary>
public static class RunLockSuggestionPipeline
{
    public sealed record Command(bool Force) : ICommand<Response>;

    public sealed record Response(string Outcome, long? SuggestionId);
    // Outcome ∈ DISABLED | THROTTLED | NO_SCARCITY | DEDUPED | BELOW_GAIN | CREATED

    internal sealed class Handler(
        IDbContext db,
        IConfigValueService config,
        IDateTimeProvider clock,
        ILockSuggestionAdvisor advisor) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command cmd, CancellationToken ct)
        {
            DateTime now = clock.UtcNow;

            // ── Gate 0 + interval self-gate ─────────────────────────────────
            bool enabled = await config.GetBoolAsync(ConfigCodes.AiLockSuggestionEnabled, false, ct);
            if (!enabled) return Result.Success(new Response("DISABLED", null));

            if (!cmd.Force)
            {
                string? lastRaw = await config.GetAsync(ConfigCodes.AiLockSuggestionLastRunAt, ct);
                decimal mins = await config.GetDecimalAsync(ConfigCodes.AiLockSuggestionIntervalMinutes, 15m, ct);
                if (mins <= 0) mins = 15;
                if (DateTime.TryParse(lastRaw, null, DateTimeStyles.RoundtripKind, out DateTime last)
                    && now - last < TimeSpan.FromMinutes((double)mins))
                    return Result.Success(new Response("THROTTLED", null));
            }
            await config.SetAsync(ConfigCodes.AiLockSuggestionLastRunAt, now.ToString("O"), null, ct);

            // expiry sweep — cheap, replaces a dedicated job
            await db.LockSuggestions
                .Where(s => (s.Status == LockSuggestionStatus.Pending || s.Status == LockSuggestionStatus.Ready)
                            && s.ExpiresAt <= now)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.Status, LockSuggestionStatus.Expired), ct);

            // ── OR cheap part: horizon (default), history, forecast, scarcity ──
            DateTime until = HorizonResolver.DefaultUntil(now);
            // Demand source is TicketItemSums (billing truth), NOT OrderItems: the demo
            // seeder writes tickets/sums only, and Ticket.OpenedAt carries the backdated
            // realistic timestamp while sums' CreatedAt is seed-time. (Bug caught in review
            // of Task 1 — OrderItems is empty on demo databases.)
            var sales = await db.TicketItemSums
                .Where(t => t.Ticket.OpenedAt >= now.AddDays(-30) && t.TotalQuantity > 0)
                .Select(t => new SaleRecord(t.ItemId, t.TotalQuantity, t.Ticket.OpenedAt))
                .ToListAsync(ct);
            var forecast = DemandForecaster.Forecast(sales, now, until);
            if (forecast.Count == 0) return Result.Success(new Response("NO_SCARCITY", null));

            var bom = await db.BomLines.Where(b => b.IsActive)
                .Select(b => new BomEntry(b.SellableItemId, b.MaterialItemId, b.Quantity))
                .ToListAsync(ct);
            var stocks = await db.ItemStocks
                .Join(db.Items, s => s.ItemId, i => i.Id,
                    (s, i) => new MaterialStock(s.ItemId, s.CurrentQty, i.LowStockThreshold))
                .ToListAsync(ct);
            var scarce = ScarcityDetector.Detect(forecast, bom, stocks);
            if (scarce.Count == 0) return Result.Success(new Response("NO_SCARCITY", null));

            // ── OR expensive part per scarce material (needed for both dedup-supersede and Gate 2) ──
            var prices = await AvgRealizedPricesAsync(db, now, forecast.Keys.ToList(), ct);
            var perMaterial = new List<(ScarceMaterial Mat, AllocationResult Alloc, List<LockCandidate> Cands)>();
            foreach (var m in scarce)
            {
                var dishes = bom.Where(b => b.MaterialId == m.MaterialId
                                            && forecast.ContainsKey(b.DishId)
                                            && prices.ContainsKey(b.DishId))
                    .Select(b => new DishDemand(b.DishId, forecast[b.DishId], b.QtyPerServing, prices[b.DishId]))
                    .ToList();
                var alloc = StockAllocator.Allocate(dishes, m.UsableQty);
                if (alloc.LockCandidates.Count > 0)
                    perMaterial.Add((m, alloc, alloc.LockCandidates.ToList()));
            }
            if (perMaterial.Count == 0) return Result.Success(new Response("NO_SCARCITY", null));
            decimal totalGain = perMaterial.Sum(x => x.Alloc.Gain);

            // ── Gate 1: dedup / supersede against open suggestions ──────────
            decimal supPct = await config.GetDecimalAsync(ConfigCodes.AiLockSuggestionSupersedePercent, 25m, ct);
            if (supPct <= 0) supPct = 25;
            var atRiskIds = perMaterial.Select(x => x.Mat.MaterialId).ToHashSet();
            var open = await db.LockSuggestions
                .Where(s => s.Status == LockSuggestionStatus.Pending || s.Status == LockSuggestionStatus.Ready)
                .Select(s => new
                {
                    s.Id, s.OrProjectedGain,
                    IngredientIds = s.Ingredients.Select(i => i.IngredientId).ToList(),
                })
                .ToListAsync(ct);
            var toSupersede = new List<long>();
            foreach (var o in open.Where(o => o.IngredientIds.Any(atRiskIds.Contains)))
            {
                decimal delta = o.OrProjectedGain == 0m ? 100m
                    : Math.Abs(totalGain - o.OrProjectedGain) / o.OrProjectedGain * 100m;
                if (delta > supPct) toSupersede.Add(o.Id);
                else atRiskIds.ExceptWith(o.IngredientIds); // covered & unchanged → drop
            }
            perMaterial = perMaterial.Where(x => atRiskIds.Contains(x.Mat.MaterialId)).ToList();
            if (perMaterial.Count == 0) return Result.Success(new Response("DEDUPED", null));
            totalGain = perMaterial.Sum(x => x.Alloc.Gain);

            // ── Gate 2: is it worth waking the LLM? ─────────────────────────
            decimal minGain = await config.GetDecimalAsync(ConfigCodes.AiLockSuggestionMinGainAmount, 100_000m, ct);
            if (minGain <= 0) minGain = 100_000m;
            if (totalGain < minGain) return Result.Success(new Response("BELOW_GAIN", null));

            // ── LLM advisor (may fail → suggestion ships "chưa qua AI") ─────
            var orPlan = new OrRecommendation(
                now, until,
                perMaterial.Select(x => new OrScarceLine(x.Mat.MaterialId, x.Mat.UsableQty, x.Mat.RequiredQty, x.Mat.ShortfallQty)).ToList(),
                perMaterial.SelectMany(x => x.Cands.Select(c =>
                    new OrLockLine(c.ItemId, x.Mat.MaterialId, c.ValueDensity, c.ProjectedConsumption, c.RevenueShare))).ToList(),
                totalGain);
            AdvisorResult? verdict = await advisor.AdviseAsync(orPlan, ct);

            decimal safety = await config.GetDecimalAsync(ConfigCodes.AiLockSuggestionSafetyRatio, 0.8m, ct);
            if (safety <= 0) safety = 0.8m;

            // ── persist ─────────────────────────────────────────────────────
            var suggestion = new LockSuggestion
            {
                Status = LockSuggestionStatus.Ready,
                HorizonUntil = verdict?.HorizonUntil ?? until,
                HorizonSource = verdict?.HorizonUntil is not null ? HorizonSource.Context : HorizonSource.Default,
                HorizonBasis = verdict?.HorizonBasis ?? "Mặc định: hết chu kỳ ca (06:00 kế tiếp)",
                OrProjectedGain = totalGain,
                LlmVerdict = verdict?.Verdict,
                LlmProjectedGain = verdict?.ProjectedGain,
                LlmReasoning = verdict?.Reasoning,
                IsBelowOrBaseline = verdict?.ProjectedGain is decimal g && g < totalGain * safety,
                AiConversationId = verdict?.ConversationId,
                AiModel = verdict?.Model,
                AiLatencyMs = verdict?.LatencyMs,
                AiTokenCount = verdict?.TokenCount,
                CreatedAt = now,
                ExpiresAt = await EndOfCurrentShiftAsync(db, now, ct),
            };
            foreach (var x in perMaterial)
                suggestion.Ingredients.Add(new LockSuggestionIngredient
                {
                    IngredientId = x.Mat.MaterialId,
                    UsableQty = x.Mat.UsableQty, RequiredQty = x.Mat.RequiredQty,
                    ShortfallQty = x.Mat.ShortfallQty, CreatedAt = now,
                });
            int sort = 0;
            var llmKept = verdict?.KeptItemIds; var llmAdded = verdict?.AddedItemIds ?? [];
            var validIds = perMaterial.SelectMany(x => x.Cands.Select(c => c.ItemId)).ToHashSet();
            foreach (var x in perMaterial)
                foreach (var c in x.Cands)
                    suggestion.Items.Add(new LockSuggestionItem
                    {
                        ItemId = c.ItemId, PrimaryIngredientId = x.Mat.MaterialId,
                        ValueDensity = c.ValueDensity, ProjectedConsumption = c.ProjectedConsumption,
                        RevenueShare = c.RevenueShare,
                        InOrRecommendation = true,
                        InLlmRecommendation = llmKept?.Contains(c.ItemId) ?? true, // no LLM ⇒ ship OR plan
                        AiReason = verdict?.ItemReasons.GetValueOrDefault(c.ItemId),
                        SortOrder = ++sort, CreatedAt = now,
                    });
            // LLM-added ids not among OR candidates: only accept ids that exist in the catalog
            foreach (int added in llmAdded.Except(validIds))
            {
                bool exists = await db.Items.AnyAsync(i => i.Id == added, ct);
                if (!exists) continue; // hallucination guard
                suggestion.Items.Add(new LockSuggestionItem
                {
                    ItemId = added,
                    PrimaryIngredientId = perMaterial[0].Mat.MaterialId,
                    InOrRecommendation = false, InLlmRecommendation = true,
                    AiReason = verdict?.ItemReasons.GetValueOrDefault(added),
                    SortOrder = ++sort, CreatedAt = now,
                });
            }

            db.LockSuggestions.Add(suggestion);
            await db.SaveChangesAsync(ct);

            if (toSupersede.Count > 0)
                await db.LockSuggestions.Where(s => toSupersede.Contains(s.Id))
                    .ExecuteUpdateAsync(u => u
                        .SetProperty(s => s.Status, LockSuggestionStatus.Superseded)
                        .SetProperty(s => s.SupersededById, suggestion.Id), ct);

            return Result.Success(new Response("CREATED", suggestion.Id));
        }

        /// <summary>Avg realized UnitPrice per dish, last 30 days — no variant resolution needed.</summary>
        private static async Task<Dictionary<int, decimal>> AvgRealizedPricesAsync(
            IDbContext db, DateTime now, List<int> itemIds, CancellationToken ct)
            => await db.TicketItemSums   // billing truth; OrderItems is empty on demo DBs
                .Where(t => itemIds.Contains(t.ItemId)
                            && t.Ticket.OpenedAt >= now.AddDays(-30) && t.UnitPrice > 0)
                .GroupBy(t => t.ItemId)
                .Select(g => new { g.Key, Avg = g.Average(t => t.UnitPrice) })
                .ToDictionaryAsync(x => x.Key, x => x.Avg, ct);

        /// <summary>End of the shift covering `now` (wall-clock; Ca Đêm crosses midnight).</summary>
        private static async Task<DateTime> EndOfCurrentShiftAsync(IDbContext db, DateTime now, CancellationToken ct)
        {
            var shifts = await db.Shifts.Where(s => s.IsActive)
                .Select(s => new { s.BeginTime, s.EndTime, s.IsNextDay }).ToListAsync(ct);
            // Giờ treo tường Việt Nam — xem chú thích ở LockSuggestionTools.GetCurrentSituationAsync.
            TimeOnly t = VietnamTime.TimeOf(now);
            DateOnly localDate = VietnamTime.DateOf(now);
            foreach (var s in shifts)
            {
                bool inShift = s.IsNextDay ? t >= s.BeginTime || t < s.EndTime
                                           : t >= s.BeginTime && t < s.EndTime;
                if (!inShift) continue;
                DateOnly endDate = s.IsNextDay && t >= s.BeginTime ? localDate.AddDays(1) : localDate;
                return VietnamTime.ToUtc(endDate, s.EndTime);
            }
            return HorizonResolver.DefaultUntil(now); // gap between shifts: fall back
        }
    }
}

// ── advisor abstraction (implemented in Phase 4; stubbed in tests) ────────────
public sealed record OrScarceLine(int MaterialId, decimal UsableQty, decimal RequiredQty, decimal ShortfallQty);
public sealed record OrLockLine(int ItemId, int MaterialId, decimal ValueDensity, decimal ProjectedConsumption, decimal RevenueShare);
public sealed record OrRecommendation(
    DateTime Now, DateTime HorizonUntil,
    IReadOnlyList<OrScarceLine> ScarceMaterials,
    IReadOnlyList<OrLockLine> LockCandidates,
    decimal ProjectedGain);
public sealed record AdvisorResult(
    string Verdict, IReadOnlyList<int> KeptItemIds, IReadOnlyList<int> AddedItemIds,
    IReadOnlyDictionary<int, string> ItemReasons, string Reasoning,
    decimal? ProjectedGain, DateTime? HorizonUntil, string? HorizonBasis,
    long? ConversationId, string? Model, int? LatencyMs, int? TokenCount);

/// <summary>LLM veto layer. Returns null when the LLM is unavailable → the OR plan ships as-is.</summary>
public interface ILockSuggestionAdvisor
{
    Task<AdvisorResult?> AdviseAsync(OrRecommendation orPlan, CancellationToken ct);
}
