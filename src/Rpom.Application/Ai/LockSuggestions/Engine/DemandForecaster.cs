namespace Rpom.Application.Ai.LockSuggestions.Engine;

/// <summary>One historical sale line: dish, quantity, timestamp.</summary>
public readonly record struct SaleRecord(int ItemId, decimal Qty, DateTime At);

/// <summary>
///     Pure per-dish demand forecast over [from, until): for each hour slot, the average quantity
///     sold at that (weekday, hour) across history; slots with no same-weekday sample fall back to
///     the overall hour-of-day average. No history for a dish ⇒ the dish is absent (never invent).
/// </summary>
public static class DemandForecaster
{
    public static IReadOnlyDictionary<int, decimal> Forecast(
        IReadOnlyCollection<SaleRecord> history, DateTime from, DateTime until)
    {
        var result = new Dictionary<int, decimal>();
        if (history.Count == 0 || until <= from) return result;

        // day-count per (weekday,hour) and per hour must count DISTINCT observed days,
        // otherwise a dish sold twice in one evening averages wrong.
        //
        // Timezone note — this block deliberately stays in UTC, unlike the rest of the codebase.
        // The buckets built here are matched ONLY against slots walked below from `from`/`until`,
        // which are UTC instants, so both sides share one basis and the lookup pairs correctly.
        // Nothing here is shown to a human or an LLM, so no label is misread. Converting one side
        // to Vietnamese time without the other would break the pairing — change both or neither.
        foreach (var byItem in history.GroupBy(h => h.ItemId))
        {
            var byDowHour = byItem
                .GroupBy(h => (h.At.DayOfWeek, h.At.Hour))
                .ToDictionary(g => g.Key,
                    g => g.Sum(x => x.Qty) / g.Select(x => x.At.Date).Distinct().Count());
            var byHour = byItem
                .GroupBy(h => h.At.Hour)
                .ToDictionary(g => g.Key,
                    g => g.Sum(x => x.Qty) / g.Select(x => x.At.Date).Distinct().Count());

            decimal total = 0m;
            // Walk whole-hour slots aligned to the clock hour, weighting each slot by the
            // fraction of it that actually falls inside [from, until). Without this, a horizon
            // starting mid-hour (e.g. 18:30) would count the 18:00 slot as fully consumed —
            // a systematic overforecast. On-the-hour `from`/`until` values are unaffected
            // (first/last slot weight = 1.0), so prior on-the-hour behavior is unchanged.
            DateTime slotStart = new(from.Year, from.Month, from.Day, from.Hour, 0, 0);
            for (; slotStart < until; slotStart = slotStart.AddHours(1))
            {
                DateTime slotEnd = slotStart.AddHours(1);
                DateTime overlapStart = slotStart > from ? slotStart : from;
                DateTime overlapEnd = slotEnd < until ? slotEnd : until;
                decimal weight = (decimal)(overlapEnd - overlapStart).TotalMinutes / 60m;
                if (weight <= 0m) continue;

                decimal slotValue = byDowHour.TryGetValue((slotStart.DayOfWeek, slotStart.Hour), out decimal exact)
                    ? exact
                    : byHour.TryGetValue(slotStart.Hour, out decimal fallback) ? fallback : 0m;
                total += slotValue * weight;
            }
            if (total > 0) result[byItem.Key] = total;
        }
        return result;
    }
}
