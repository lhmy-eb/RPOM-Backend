namespace Rpom.Application.Ai.LockSuggestions.Engine;

public readonly record struct BomEntry(int DishId, int MaterialId, decimal QtyPerServing);
public readonly record struct MaterialStock(int MaterialId, decimal CurrentQty, decimal? Threshold);
public sealed record ScarceMaterial(int MaterialId, decimal UsableQty, decimal RequiredQty, decimal ShortfallQty);

/// <summary>
///     required(material) = Σ forecast(dish) × bomQty; usable = CurrentQty − (Threshold ?? 0).
///     The floor is where SendOrder starts rejecting carts, so it is the real deadline (spec §3).
///     Contract: a material that is demanded (present in BOM + forecast) but ABSENT from
///     <paramref name="stocks"/> is treated as zero stock — never as infinite/unlimited. This
///     matches production: StockAvailabilityService reads currentQty via GetValueOrDefault (⇒ 0),
///     and SendOrder blocks on it. A stock row for a material nobody demands is simply ignored.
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

        var stockByMaterial = stocks.ToDictionary(s => s.MaterialId);

        var result = new List<ScarceMaterial>();
        foreach (var (materialId, req) in required)
        {
            MaterialStock stock = stockByMaterial.TryGetValue(materialId, out MaterialStock found)
                ? found
                : new MaterialStock(materialId, CurrentQty: 0m, Threshold: null); // missing ⇒ zero, not infinite
            decimal usable = stock.CurrentQty - (stock.Threshold ?? 0m);
            if (req > usable)
                result.Add(new ScarceMaterial(materialId, usable, req, req - usable));
        }
        return result;
    }
}
