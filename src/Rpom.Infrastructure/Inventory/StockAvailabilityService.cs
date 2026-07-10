using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Domain.Sales;

namespace Rpom.Infrastructure.Inventory;

/// <summary>
///     Read-only low-stock gate for <c>SendOrder</c>. Mirrors <see cref="StockMovementService"/>'s deduction
///     expansion (recipe → BOM materials in base UoM; directly-stockable → the item itself) to find the target
///     stockable items, builds the shared pool (current stock − all PENDING line/component demand), then flags
///     any cart line whose targets fall below their <see cref="Rpom.Domain.Menu.Item.LowStockThreshold"/>.
/// </summary>
internal sealed class StockAvailabilityService(IDbContext db, IUomConverter uom) : IStockAvailabilityService
{
    private readonly record struct Flags(bool IsStockable, bool HasRecipe, string Name);

    public async Task<IReadOnlyList<CartShortage>> CheckCartAsync(
        IReadOnlyList<long> cartItemIds, CancellationToken ct)
    {
        if (cartItemIds.Count == 0) return [];

        var idSet = cartItemIds.ToHashSet();
        var cartItems = await db.CartItems
            .Where(c => idSet.Contains(c.Id) && c.Quantity > 0)
            .Select(c => new { c.Id, c.ItemId, c.Quantity })
            .OrderBy(c => c.Id)
            .ToListAsync(ct);
        if (cartItems.Count == 0) return [];

        var cartLineIds = cartItems.Select(c => c.Id).ToList();
        var cartDetails = await db.CartItemDetails
            .Where(d => cartLineIds.Contains(d.CartItemId))
            .Select(d => new { d.CartItemId, d.ItemId, d.Quantity })
            .ToListAsync(ct);
        var detailsByCart = cartDetails
            .GroupBy(d => d.CartItemId)
            .ToDictionary(g => g.Key, g => g.Select(d => (d.ItemId, d.Quantity)).ToList());

        // Committed-but-not-yet-deducted demand: every PENDING order line + set-menu component, all stations.
        var pendingLines = await db.OrderItems
            .Where(o => o.Status == OrderItemStatus.Pending && o.Quantity > 0)
            .Select(o => new { o.ItemId, o.Quantity })
            .ToListAsync(ct);
        var pendingComps = await db.OrderItemDetails
            .Where(d => d.Status == OrderItemStatus.Pending)
            .Select(d => new { d.ItemId, Qty = d.Quantity * d.OrderItem.Quantity })
            .ToListAsync(ct);

        // Item flags + BOM for every item we may expand (cart + pending).
        var allItemIds = cartItems.Select(c => c.ItemId)
            .Concat(cartDetails.Select(d => d.ItemId))
            .Concat(pendingLines.Select(o => o.ItemId))
            .Concat(pendingComps.Select(d => d.ItemId))
            .Distinct().ToList();

        var flags = (await db.Items
                .Where(i => allItemIds.Contains(i.Id))
                .Select(i => new { i.Id, i.IsStockable, i.HasRecipe, i.Name })
                .ToListAsync(ct))
            .ToDictionary(i => i.Id, i => new Flags(i.IsStockable, i.HasRecipe, i.Name));

        var recipeIds = flags.Where(kv => kv.Value.HasRecipe).Select(kv => kv.Key).ToList();
        var bomRows = recipeIds.Count == 0
            ? []
            : await db.BomLines
                .Where(bl => recipeIds.Contains(bl.SellableItemId) && bl.IsActive)
                .Select(bl => new
                {
                    bl.SellableItemId, bl.MaterialItemId, bl.Quantity, bl.UomId,
                    MaterialBaseUomId = bl.MaterialItem.BaseUomId
                })
                .ToListAsync(ct);

        // Pre-convert each BOM line to the material's base UoM once (per-unit-of-sellable).
        var bomByItem = new Dictionary<int, List<(int MaterialId, decimal PerUnitBase)>>();
        foreach (var bl in bomRows)
        {
            decimal perUnitBase = await uom.ToBaseAsync(
                bl.MaterialItemId, bl.MaterialBaseUomId, bl.UomId, bl.Quantity, ct) ?? bl.Quantity;
            if (!bomByItem.TryGetValue(bl.SellableItemId, out var list))
                bomByItem[bl.SellableItemId] = list = [];
            list.Add((bl.MaterialItemId, perUnitBase));
        }

        // Expand (item, units) into stockable consumption: recipe → BOM materials; stockable → itself.
        void Expand(int itemId, decimal units, Dictionary<int, decimal> into)
        {
            if (units <= 0 || !flags.TryGetValue(itemId, out var f)) return;
            if (f.HasRecipe)
            {
                foreach (var (mat, per) in bomByItem.GetValueOrDefault(itemId) ?? [])
                    into[mat] = into.GetValueOrDefault(mat) + per * units;
            }
            else if (f.IsStockable)
            {
                into[itemId] = into.GetValueOrDefault(itemId) + units;
            }
        }

        var pending = new Dictionary<int, decimal>();
        foreach (var o in pendingLines) Expand(o.ItemId, o.Quantity, pending);
        foreach (var d in pendingComps) Expand(d.ItemId, d.Qty, pending);

        // Per-cart-line target stockable items + the batch's total demand. The gate compares
        // (stock − pending − this batch's demand) to the threshold, so the cart being sent IS counted.
        var lineTargets = new Dictionary<long, HashSet<int>>();
        var cartDemand = new Dictionary<int, decimal>();
        foreach (var c in cartItems)
        {
            var req = new Dictionary<int, decimal>();
            Expand(c.ItemId, c.Quantity, req);
            foreach (var (detailItemId, detailQty) in detailsByCart.GetValueOrDefault(c.Id) ?? [])
                Expand(detailItemId, detailQty * c.Quantity, req);
            lineTargets[c.Id] = req.Keys.ToHashSet();
            foreach (var (mat, qty) in req)
                cartDemand[mat] = cartDemand.GetValueOrDefault(mat) + qty;
        }

        var targetIds = lineTargets.Values.SelectMany(x => x)
            .Concat(pending.Keys)
            .Distinct().ToList();
        if (targetIds.Count == 0) return [];

        // Stockable item info: current stock, low-stock threshold, name (materials aren't in `flags`).
        var stockInfo = (await db.Items
                .Where(i => targetIds.Contains(i.Id))
                .Select(i => new { i.Id, i.Name, i.LowStockThreshold })
                .ToListAsync(ct))
            .ToDictionary(i => i.Id, i => (i.Name, Threshold: i.LowStockThreshold ?? 0m));
        var currentQty = await db.ItemStocks
            .Where(s => targetIds.Contains(s.ItemId))
            .ToDictionaryAsync(s => s.ItemId, s => s.CurrentQty, ct);

        var shortages = new List<CartShortage>();
        foreach (var c in cartItems)
        {
            var lineShorts = new List<StockShortage>();
            foreach (int t in lineTargets[c.Id])
            {
                decimal available = currentQty.GetValueOrDefault(t)
                    - pending.GetValueOrDefault(t) - cartDemand.GetValueOrDefault(t);
                var (name, threshold) = stockInfo.TryGetValue(t, out var si) ? si : ("", 0m);
                if (available < threshold)
                    lineShorts.Add(new StockShortage(t, name, available, threshold));
            }

            if (lineShorts.Count > 0)
            {
                shortages.Add(new CartShortage(
                    c.Id, c.ItemId,
                    flags.TryGetValue(c.ItemId, out var cf) ? cf.Name : "",
                    lineShorts.OrderBy(s => s.ItemId).ToList()));
            }
        }

        return shortages;
    }
}
