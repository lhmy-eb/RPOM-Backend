namespace Rpom.Application.Ai.LockSuggestions.Engine;

public readonly record struct BomEntry(int DishId, int MaterialId, decimal QtyPerServing);
public readonly record struct MaterialStock(int MaterialId, decimal CurrentQty, decimal? Threshold);
public sealed record ScarceMaterial(int MaterialId, decimal UsableQty, decimal RequiredQty, decimal ShortfallQty);

/// <summary>
///     required(material) = Σ forecast(dish) × bomQty; usable = CurrentQty − (Threshold ?? 0).
///     The floor is where SendOrder starts rejecting carts, so it is the real deadline (spec §3).
/// </summary>
public static class ScarcityDetector
{
    public static IReadOnlyList<ScarceMaterial> Detect(
        IReadOnlyDictionary<int, decimal> dishForecast,
        IReadOnlyCollection<BomEntry> bom,
        IReadOnlyCollection<MaterialStock> stocks)
    {
        var required = bom
            .Where(b => dishForecast.ContainsKey(b.DishId))
            .GroupBy(b => b.MaterialId)
            .ToDictionary(g => g.Key, g => g.Sum(b => dishForecast[b.DishId] * b.QtyPerServing));

        var result = new List<ScarceMaterial>();
        foreach (var s in stocks)
        {
            if (!required.TryGetValue(s.MaterialId, out decimal req)) continue;
            decimal usable = s.CurrentQty - (s.Threshold ?? 0m);
            if (req > usable)
                result.Add(new ScarceMaterial(s.MaterialId, usable, req, req - usable));
        }
        return result;
    }
}
