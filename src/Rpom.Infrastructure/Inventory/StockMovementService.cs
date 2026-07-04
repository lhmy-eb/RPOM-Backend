using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;

namespace Rpom.Infrastructure.Inventory;

internal sealed class StockMovementService(
    IDbContext dbContext,
    IDateTimeProvider clock,
    IUomConverter uomConverter) : IStockMovementService
{
    public async Task<StockMovement> CreateManualAsync(
        int itemId, string movementType, decimal signedQty,
        string? reason, int staffId, DateTime now, CancellationToken ct)
    {
        // Defensive: caller handler already validated, but guard against misuse.
        var item = await dbContext.Items
            .Where(x => x.Id == itemId)
            .Select(x => new { x.IsStockable })
            .FirstOrDefaultAsync(ct);
        if (item is null || !item.IsStockable)
            throw new InvalidOperationException($"Item {itemId} is not stockable or not found.");

        decimal lastBalance = await GetLastBalanceAsync(itemId, ct);
        decimal newBalance = lastBalance + signedQty;

        var movement = new StockMovement
        {
            ItemId = itemId,
            MovementType = movementType,
            QtyInBase = signedQty,
            BalanceAfter = newBalance,
            ReferenceType = StockMovementReferenceType.Manual,
            Reason = reason,
            CreatedByStaffId = staffId,
            CreatedAt = now
        };
        dbContext.StockMovements.Add(movement);

        await UpsertItemStockAsync(itemId, newBalance, now, ct);
        await dbContext.SaveChangesAsync(ct);

        return movement;
    }

    public async Task DeductAsync(long orderItemId, int staffId, CancellationToken ct)
    {
        var orderItem = await dbContext.OrderItems
            .Include(oi => oi.Item)
            .FirstOrDefaultAsync(oi => oi.Id == orderItemId, ct);
        if (orderItem is null) return;
        if (orderItem.Quantity <= 0) return; // refund / zero-qty lines

        var item = orderItem.Item;
        // A recipe dish is itself NOT stockable — it consumes stockable materials via BOM.
        // Only skip when the item neither has a recipe nor is a directly-stockable item.
        if (item is null || (!item.IsStockable && !item.HasRecipe)) return;

        DateTime now = clock.UtcNow;

        if (item.HasRecipe)
        {
            // BomLine.Quantity is expressed in BomLine.UomId; convert to the material's base UoM.
            var bomLines = await dbContext.BomLines
                .Where(bl => bl.SellableItemId == item.Id && bl.IsActive)
                .Select(bl => new
                {
                    bl.MaterialItemId,
                    bl.Quantity,
                    bl.UomId,
                    MaterialBaseUomId = bl.MaterialItem.BaseUomId
                })
                .ToListAsync(ct);

            foreach (var bl in bomLines)
            {
                decimal perUnitBase = await uomConverter.ToBaseAsync(
                    bl.MaterialItemId, bl.MaterialBaseUomId, bl.UomId, bl.Quantity, ct)
                    ?? bl.Quantity; // fallback: treat as base if no conversion (BOM validator prevents this)
                decimal signedQty = -(perUnitBase * orderItem.Quantity);
                decimal lastBalance = await GetLastBalanceAsync(bl.MaterialItemId, ct);
                decimal newBalance = lastBalance + signedQty;

                dbContext.StockMovements.Add(new StockMovement
                {
                    ItemId = bl.MaterialItemId,
                    MovementType = StockMovementType.Deduct,
                    QtyInBase = signedQty,
                    BalanceAfter = newBalance,
                    ReferenceType = StockMovementReferenceType.OrderDish,
                    ReferenceId = orderItemId,
                    Reason = $"BOM: {item.Code} x{orderItem.Quantity}",
                    CreatedByStaffId = staffId,
                    CreatedAt = now
                });

                await UpsertItemStockAsync(bl.MaterialItemId, newBalance, now, ct);
            }
        }
        else
        {
            // Non-recipe stockable item: deduct the item itself.
            decimal signedQty = -orderItem.Quantity;
            decimal lastBalance = await GetLastBalanceAsync(item.Id, ct);
            decimal newBalance = lastBalance + signedQty;

            dbContext.StockMovements.Add(new StockMovement
            {
                ItemId = item.Id,
                MovementType = StockMovementType.Deduct,
                QtyInBase = signedQty,
                BalanceAfter = newBalance,
                ReferenceType = StockMovementReferenceType.OrderDish,
                ReferenceId = orderItemId,
                CreatedByStaffId = staffId,
                CreatedAt = now
            });

            await UpsertItemStockAsync(item.Id, newBalance, now, ct);
        }

        await dbContext.SaveChangesAsync(ct);
    }

    public async Task DeductComponentAsync(int orderItemDetailId, int staffId, CancellationToken ct)
    {
        var detail = await dbContext.OrderItemDetails
            .Include(d => d.Item)
            .Include(d => d.OrderItem)
            .FirstOrDefaultAsync(d => d.Id == orderItemDetailId, ct);
        if (detail is null) return;

        var item = detail.Item;
        if (item is null || (!item.IsStockable && !item.HasRecipe)) return;

        decimal totalQty = detail.OrderItem.Quantity * detail.Quantity;
        if (totalQty <= 0) return;

        DateTime now = clock.UtcNow;
        long parentOrderItemId = detail.OrderItemId;

        if (item.HasRecipe)
        {
            var bomLines = await dbContext.BomLines
                .Where(bl => bl.SellableItemId == item.Id && bl.IsActive)
                .Select(bl => new
                {
                    bl.MaterialItemId,
                    bl.Quantity,
                    bl.UomId,
                    MaterialBaseUomId = bl.MaterialItem.BaseUomId
                })
                .ToListAsync(ct);

            foreach (var bl in bomLines)
            {
                decimal perUnitBase = await uomConverter.ToBaseAsync(
                    bl.MaterialItemId, bl.MaterialBaseUomId, bl.UomId, bl.Quantity, ct)
                    ?? bl.Quantity;
                decimal signedQty = -(perUnitBase * totalQty);
                decimal lastBalance = await GetLastBalanceAsync(bl.MaterialItemId, ct);
                decimal newBalance = lastBalance + signedQty;

                dbContext.StockMovements.Add(new StockMovement
                {
                    ItemId = bl.MaterialItemId,
                    MovementType = StockMovementType.Deduct,
                    QtyInBase = signedQty,
                    BalanceAfter = newBalance,
                    ReferenceType = StockMovementReferenceType.OrderDish,
                    ReferenceId = parentOrderItemId,
                    Reason = $"Set component BOM: {item.Code} x{totalQty}",
                    CreatedByStaffId = staffId,
                    CreatedAt = now
                });

                await UpsertItemStockAsync(bl.MaterialItemId, newBalance, now, ct);
            }
        }
        else
        {
            decimal signedQty = -totalQty;
            decimal lastBalance = await GetLastBalanceAsync(item.Id, ct);
            decimal newBalance = lastBalance + signedQty;

            dbContext.StockMovements.Add(new StockMovement
            {
                ItemId = item.Id,
                MovementType = StockMovementType.Deduct,
                QtyInBase = signedQty,
                BalanceAfter = newBalance,
                ReferenceType = StockMovementReferenceType.OrderDish,
                ReferenceId = parentOrderItemId,
                Reason = $"Set component: {item.Code} x{totalQty}",
                CreatedByStaffId = staffId,
                CreatedAt = now
            });

            await UpsertItemStockAsync(item.Id, newBalance, now, ct);
        }

        await dbContext.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ReturnIngredient>> GetReturnBreakdownAsync(
        long refundOrderItemId, CancellationToken ct)
    {
        var refund = await dbContext.OrderItems
            .Include(oi => oi.Item)
            .FirstOrDefaultAsync(oi => oi.Id == refundOrderItemId, ct);
        if (refund is null || refund.Quantity >= 0) return [];

        return await BuildBreakdownAsync(refund.Item, -refund.Quantity, ct);
    }

    public async Task RestockReturnLinesAsync(
        long refundOrderItemId, IReadOnlyList<ReturnIngredient> lines, int staffId, CancellationToken ct)
    {
        // Idempotency: already restocked for this refund line → no-op.
        bool already = await dbContext.StockMovements.AnyAsync(
            sm => sm.ReferenceType == StockMovementReferenceType.OrderReturn
                  && sm.ReferenceId == refundOrderItemId, ct);
        if (already || lines.Count == 0) return;

        await PostReturnLinesAsync(lines, StockMovementReferenceType.OrderReturn, refundOrderItemId, staffId, ct);
        await dbContext.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ReturnIngredient>> GetComponentReturnBreakdownAsync(
        int refundOrderItemDetailId, CancellationToken ct)
    {
        var detail = await dbContext.OrderItemDetails
            .Include(d => d.Item)
            .Include(d => d.OrderItem)
            .FirstOrDefaultAsync(d => d.Id == refundOrderItemDetailId, ct);
        if (detail is null) return [];

        // Parent refund line carries negative Quantity; component Quantity is per-set positive.
        decimal units = -detail.OrderItem.Quantity * detail.Quantity;
        if (units <= 0) return [];

        return await BuildBreakdownAsync(detail.Item, units, ct);
    }

    public async Task RestockReturnComponentLinesAsync(
        int refundOrderItemDetailId, IReadOnlyList<ReturnIngredient> lines, int staffId, CancellationToken ct)
    {
        bool already = await dbContext.StockMovements.AnyAsync(
            sm => sm.ReferenceType == StockMovementReferenceType.OrderReturnComponent
                  && sm.ReferenceId == refundOrderItemDetailId, ct);
        if (already || lines.Count == 0) return;

        await PostReturnLinesAsync(
            lines, StockMovementReferenceType.OrderReturnComponent, refundOrderItemDetailId, staffId, ct);
        await dbContext.SaveChangesAsync(ct);
    }

    /// <summary>
    ///     Expand an item into the stockable amounts it consumes for <paramref name="units"/> sold/returned
    ///     units: recipe → each active BOM material (converted to base UoM) × units; stockable non-recipe →
    ///     the item itself × units; otherwise empty.
    /// </summary>
    private async Task<IReadOnlyList<ReturnIngredient>> BuildBreakdownAsync(
        Item? item, decimal units, CancellationToken ct)
    {
        if (item is null || units <= 0 || (!item.IsStockable && !item.HasRecipe))
            return [];

        if (item.HasRecipe)
        {
            var bomLines = await dbContext.BomLines
                .Where(bl => bl.SellableItemId == item.Id && bl.IsActive)
                .Select(bl => new
                {
                    bl.MaterialItemId,
                    bl.Quantity,
                    bl.UomId,
                    MaterialBaseUomId = bl.MaterialItem.BaseUomId
                })
                .ToListAsync(ct);

            var result = new List<ReturnIngredient>(bomLines.Count);
            foreach (var bl in bomLines)
            {
                decimal perUnitBase = await uomConverter.ToBaseAsync(
                    bl.MaterialItemId, bl.MaterialBaseUomId, bl.UomId, bl.Quantity, ct)
                    ?? bl.Quantity;
                result.Add(new ReturnIngredient(bl.MaterialItemId, perUnitBase * units));
            }
            return result;
        }

        return [new ReturnIngredient(item.Id, units)];
    }

    /// <summary>Post a RETURN_IN row per line (positive qty) under one polymorphic reference.</summary>
    private async Task PostReturnLinesAsync(
        IReadOnlyList<ReturnIngredient> lines, string referenceType, long referenceId,
        int staffId, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        foreach (var line in lines)
        {
            if (line.BaseQty <= 0) continue;
            decimal lastBalance = await GetLastBalanceAsync(line.ItemId, ct);
            decimal newBalance = lastBalance + line.BaseQty;

            dbContext.StockMovements.Add(new StockMovement
            {
                ItemId = line.ItemId,
                MovementType = StockMovementType.ReturnIn,
                QtyInBase = line.BaseQty,
                BalanceAfter = newBalance,
                ReferenceType = referenceType,
                ReferenceId = referenceId,
                Reason = $"Hoàn kho trả hàng x{line.BaseQty}",
                CreatedByStaffId = staffId,
                CreatedAt = now
            });

            await UpsertItemStockAsync(line.ItemId, newBalance, now, ct);
        }
    }

    private async Task<decimal> GetLastBalanceAsync(int itemId, CancellationToken ct)
    {
        var last = await dbContext.StockMovements
            .Where(sm => sm.ItemId == itemId)
            .OrderByDescending(sm => sm.Id)
            .Select(sm => (decimal?)sm.BalanceAfter)
            .FirstOrDefaultAsync(ct);
        return last ?? 0m;
    }

    private async Task UpsertItemStockAsync(int itemId, decimal currentQty, DateTime now, CancellationToken ct)
    {
        var stock = await dbContext.ItemStocks
            .FirstOrDefaultAsync(s => s.ItemId == itemId, ct);

        if (stock is null)
        {
            stock = new ItemStock { ItemId = itemId };
            dbContext.ItemStocks.Add(stock);
        }

        stock.CurrentQty = currentQty;
        stock.LastMovementAt = now;
        stock.UpdatedAt = now;
    }
}
