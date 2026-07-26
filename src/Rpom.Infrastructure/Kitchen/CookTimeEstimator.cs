using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Kitchen;
using Rpom.Application.Configuration;
using Rpom.Application.Kitchen.CookSuggestions;

namespace Rpom.Infrastructure.Kitchen;

/// <summary>
///     Median cook time (ReadyAt-StartCookAt) per ItemId, pooled across OrderItem and
///     OrderItemDetail observations. The whole sample map is cached with a TTL because the KDS
///     polls every few seconds and recomputing medians per request would be wasteful.
/// </summary>
internal sealed class CookTimeEstimator(
    IDbContext db, IDateTimeProvider clock, IConfigValueService config, IMemoryCache cache) : ICookTimeEstimator
{
    private const string CacheKey = "kitchen.cook_time_samples";

    public async Task<IReadOnlyDictionary<int, double>> GetMedianMinutesAsync(
        IReadOnlyCollection<int> itemIds, CancellationToken ct = default)
    {
        if (itemIds.Count == 0) return new Dictionary<int, double>();

        int minSamples = await config.GetIntAsync(ConfigCodes.KitchenAtcEstimatorMinSamples, 5, ct);
        int defaultPrep = await config.GetIntAsync(ConfigCodes.KitchenLateThresholdMinutes, 15, ct);
        int refreshMin = await config.GetIntAsync(ConfigCodes.KitchenAtcEstimatorRefreshMinutes, 10, ct);

        Dictionary<int, List<double>> samplesByItem =
            (await cache.GetOrCreateAsync(CacheKey, async entry =>
            {
                // Clamp: refreshMin is DB-editable and 0 is a natural "don't cache" value for an
                // operator to enter, but TimeSpan.FromMinutes(0) throws for AbsoluteExpiration.
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(Math.Max(1, refreshMin));
                return await BuildSamplesAsync(ct);
            }))!;

        Dictionary<int, int?> prepById = await db.Items
            .Where(i => itemIds.Contains(i.Id))
            .Select(i => new { i.Id, i.PrepMinutes })
            .ToDictionaryAsync(x => x.Id, x => x.PrepMinutes, ct);

        var result = new Dictionary<int, double>(itemIds.Count);
        foreach (int id in itemIds)
        {
            IReadOnlyList<double> samples = samplesByItem.TryGetValue(id, out List<double>? s)
                ? s : Array.Empty<double>();
            int? prep = prepById.TryGetValue(id, out int? pm) ? pm : null;
            result[id] = CookTimeEstimation.Resolve(samples, prep, defaultPrep, minSamples);
        }
        return result;
    }

    private async Task<Dictionary<int, List<double>>> BuildSamplesAsync(CancellationToken ct)
    {
        int windowDays = Math.Clamp(await config.GetIntAsync(ConfigCodes.KitchenAtcEstimatorWindowDays, 30, ct), 1, 90);
        int cap = await config.GetIntAsync(ConfigCodes.KitchenAtcEstimatorOutlierCapMinutes, 240, ct);
        DateTime since = clock.UtcNow.AddDays(-windowDays);
        var map = new Dictionary<int, List<double>>();

        // Timestamps are projected raw and subtracted in memory: TimeSpan.TotalMinutes has no
        // SQL translation, so doing it in the query would fail at runtime.
        var lineRaw = await db.OrderItems
            .Where(o => o.StartCookAt != null && o.ReadyAt != null && o.ReadyAt >= since
                        && o.ReadyAt > o.StartCookAt && o.OriginalOrderItemId == null)
            .Select(o => new { o.ItemId, Start = o.StartCookAt!.Value, Ready = o.ReadyAt!.Value })
            .ToListAsync(ct);
        foreach (var r in lineRaw) Add(map, r.ItemId, (r.Ready - r.Start).TotalMinutes, cap);

        var compRaw = await db.OrderItemDetails
            .Where(d => d.StartCookAt != null && d.ReadyAt != null && d.ReadyAt >= since
                        && d.ReadyAt > d.StartCookAt && d.OrderItem.OriginalOrderItemId == null)
            .Select(d => new { d.ItemId, Start = d.StartCookAt!.Value, Ready = d.ReadyAt!.Value })
            .ToListAsync(ct);
        foreach (var r in compRaw) Add(map, r.ItemId, (r.Ready - r.Start).TotalMinutes, cap);

        return map;

        static void Add(Dictionary<int, List<double>> m, int itemId, double minutes, int cap)
        {
            if (minutes <= 0 || minutes > cap) return;
            if (!m.TryGetValue(itemId, out List<double>? list)) { list = []; m[itemId] = list; }
            list.Add(minutes);
        }
    }
}
