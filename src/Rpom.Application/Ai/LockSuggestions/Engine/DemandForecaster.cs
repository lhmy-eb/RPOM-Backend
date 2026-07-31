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
            for (DateTime t = from; t < until; t = t.AddHours(1))
            {
                if (byDowHour.TryGetValue((t.DayOfWeek, t.Hour), out decimal exact))
                    total += exact;
                else if (byHour.TryGetValue(t.Hour, out decimal fallback))
                    total += fallback;
            }
            if (total > 0) result[byItem.Key] = total;
        }
        return result;
    }
}
