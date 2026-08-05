using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Reports;
using Rpom.Domain.Common;
using Rpom.Domain.Inventory;

namespace Rpom.Application.Reports.IngredientConsumption;

public static class IngredientConsumption
{
    public sealed record Query(ReportFilter Filter, int? ItemId = null) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(
        int IngredientItemId, string IngredientCode, string IngredientName,
        string BaseUomCode, decimal TotalConsumedQty,
        decimal CurrentStock, decimal PercentUsed);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            var from = q.Filter.FromDate ?? DateTime.UtcNow.Date.AddDays(-30);
            var to = q.Filter.ToDate ?? DateTime.UtcNow.Date.AddDays(1).AddTicks(-1);

            // Actual consumption from the StockMovement ledger — the source of truth written by
            // StockMovementService on cook (DEDUCT). QtyInBase is negative and ALREADY converted to
            // the material's base UoM, and covers BOTH recipe-material deductions and direct-stockable
            // item deductions. This replaces the old theoretical "sold qty × BOM qty" estimate, which
            // ignored UoM conversion, missed direct-stockable items, and used close-time not cook-time.
            // Note: stock/ledger are restaurant-wide (no per-counter stock), so CounterId is not applied.
            var deductQuery = db.StockMovements
                .Where(m => m.MovementType == StockMovementType.Deduct
                    && m.CreatedAt >= from && m.CreatedAt <= to);
            if (q.ItemId.HasValue)
                deductQuery = deductQuery.Where(m => m.ItemId == q.ItemId.Value);

            var consumption = await deductQuery
                .GroupBy(m => m.ItemId)
                .Select(g => new { ItemId = g.Key, Consumed = -g.Sum(m => m.QtyInBase) }) // DEDUCT is negative → negate
                .ToListAsync(ct);

            var itemIds = consumption.Select(c => c.ItemId).ToList();
            if (itemIds.Count == 0)
                return Result.Success<IReadOnlyList<Response>>([]);

            var items = await db.Items
                .Where(i => itemIds.Contains(i.Id))
                .Select(i => new { i.Id, i.Code, i.Name, BaseUomCode = i.BaseUom.Code })
                .ToListAsync(ct);
            var itemDict = items.ToDictionary(i => i.Id);

            var stockDict = (await db.ItemStocks
                .Where(s => itemIds.Contains(s.ItemId))
                .ToListAsync(ct))
                .ToDictionary(s => s.ItemId, s => s.CurrentQty);

            var result = consumption
                .Where(c => itemDict.ContainsKey(c.ItemId))
                .Select(c =>
                {
                    var info = itemDict[c.ItemId];
                    decimal consumed = c.Consumed;
                    decimal currentStock = stockDict.GetValueOrDefault(c.ItemId, 0m);
                    // % of the period's total availability (start-of-period stock ≈ current + consumed)
                    // that was consumed. remaining ≤ 0 with consumption means fully drawn down → 100%.
                    decimal available = currentStock + consumed;
                    decimal percentUsed = available > 0 ? consumed / available * 100 : 100;
                    return new Response(info.Id, info.Code, info.Name, info.BaseUomCode,
                        consumed, currentStock, percentUsed);
                })
                .OrderByDescending(r => r.TotalConsumedQty)
                .ToList();

            return Result.Success<IReadOnlyList<Response>>(result);
        }
    }
}
