using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     DEMO layer — recipes (BomLines), opening stock and a DEDUCT history consistent with the
///     ticket history seeded by <see cref="DemoOperationsSeeder"/>. Movements go through
///     <see cref="IStockMovementService"/> so ItemStock/BalanceAfter stay derived, never
///     hand-written.
///     <para>
///         Tables owned: BomLines, StockMovements, ItemStocks (via the service), plus
///         Item.LowStockThreshold on the 5 highest-usage materials.
///     </para>
///     <para>
///         Reads master data from DB (seeded by DemoMenuSeeder) and order history seeded by
///         DemoOperationsSeeder — the daily per-material demand used to build the DEDUCT history
///         is derived from the very same OrderItems, so the AI lock-suggestion forecaster and the
///         demo stock ledger always tell the same story.
///     </para>
/// </summary>
public sealed class DemoInventorySeeder(
    IServiceScopeFactory scopeFactory,
    ILogger<DemoInventorySeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stockService = scope.ServiceProvider.GetRequiredService<IStockMovementService>();
        var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();

        if (await db.BomLines.AnyAsync(ct))
        {
            logger.LogInformation("DemoInventorySeeder: BOM already present, skipping.");
            return;
        }

        DateTime now = clock.UtcNow;
        var rng = new Random(43); // fixed seed, distinct from DemoOperationsSeeder's 42

        // ── materials: stockable items under NGUYEN_VAT_LIEU; dishes: recipe items under HANG_BAN ──
        string? nvlPath = await db.Categories
            .Where(c => c.Code == CategoryCodes.NguyenVatLieu).Select(c => c.Path)
            .FirstOrDefaultAsync(ct);
        string? hbPath = await db.Categories
            .Where(c => c.Code == CategoryCodes.HangBan).Select(c => c.Path)
            .FirstOrDefaultAsync(ct);
        if (nvlPath is null || hbPath is null)
        {
            logger.LogWarning("DemoInventorySeeder: category roots missing, skipping.");
            return;
        }

        var materials = await db.Items
            .Where(i => i.IsStockable && i.IsActive
                && i.ItemCategories.Any(ic => ic.IsMain && ic.Category.Path.StartsWith(nvlPath)))
            .Select(i => new { i.Id, i.BaseUomId, i.Name })
            .ToListAsync(ct);
        var dishes = await db.Items
            .Where(i => i.HasRecipe && i.IsActive
                && i.ItemCategories.Any(ic => ic.IsMain && ic.Category.Path.StartsWith(hbPath)))
            .Select(i => new { i.Id })
            .ToListAsync(ct);
        if (materials.Count == 0 || dishes.Count == 0)
        {
            logger.LogWarning("DemoInventorySeeder: no materials or recipe dishes found, skipping.");
            return;
        }

        // ── 1. BOM: every recipe dish uses 1-3 materials, qty in the MATERIAL's base uom ──
        foreach (var dish in dishes)
        {
            int nMat = 1 + rng.Next(3);
            foreach (var mat in materials.OrderBy(_ => rng.Next()).Take(nMat))
            {
                db.BomLines.Add(new BomLine
                {
                    SellableItemId = dish.Id,
                    MaterialItemId = mat.Id,
                    // 0.05–0.40 base units per serving (e.g. kg): believable kitchen quantities
                    Quantity = Math.Round(0.05m + (decimal)rng.NextDouble() * 0.35m, 2),
                    UomId = mat.BaseUomId,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
        }
        await db.SaveChangesAsync(ct);

        // ── 2. daily per-material demand derived from the ALREADY-SEEDED order history ──
        // (consistency: forecaster reads OrderItems; stock history must tell the same story)
        var dailyDemand = await db.OrderItems
            .Where(o => o.CreatedAt >= now.AddDays(-7))
            .Join(db.BomLines, o => o.ItemId, b => b.SellableItemId,
                (o, b) => new { b.MaterialItemId, Qty = o.Quantity * b.Quantity, Day = o.CreatedAt.Date })
            .GroupBy(x => new { x.MaterialItemId, x.Day })
            .Select(g => new { g.Key.MaterialItemId, g.Key.Day, Total = g.Sum(x => x.Qty) })
            .ToListAsync(ct);
        var avgDaily = dailyDemand.GroupBy(d => d.MaterialItemId)
            .ToDictionary(g => g.Key, g => g.Average(x => x.Total));

        // ── 3. LowStockThreshold on exactly the 5 highest-usage materials ──
        var byUsage = materials.OrderByDescending(m => avgDaily.GetValueOrDefault(m.Id)).ToList();
        var keyed = byUsage.Take(5).ToList();
        var keyIds = keyed.Select(k => k.Id).ToHashSet();
        var keyEntities = await db.Items.Where(i => keyIds.Contains(i.Id)).ToListAsync(ct);
        foreach (var e in keyEntities)
        {
            e.LowStockThreshold = Math.Round((decimal)avgDaily.GetValueOrDefault(e.Id) * 0.5m, 2);
        }
        await db.SaveChangesAsync(ct);

        // bootstrap-staff id for movement audit
        int staffId = await db.StaffAccounts.OrderBy(s => s.Id).Select(s => s.Id).FirstAsync(ct);

        // ── 4. chronological history: STOCK_IN (day -14), then daily DEDUCTs ──
        foreach (var mat in materials)
        {
            decimal daily = (decimal)avgDaily.GetValueOrDefault(mat.Id);
            if (daily <= 0) daily = 0.5m; // unused material: token stock, no deducts

            // tight for the 2 heaviest materials: ~9 days of cover consumed over 7 → thin now
            bool tight = byUsage.Take(2).Any(t => t.Id == mat.Id);
            decimal opening = Math.Round(daily * (tight ? 9.0m : 20m), 2);

            await stockService.CreateManualAsync(mat.Id, StockMovementType.StockIn, opening,
                "Seed: nhập kho đầu kỳ (demo)", staffId, now.AddDays(-14), ct);

            foreach (var d in dailyDemand.Where(x => x.MaterialItemId == mat.Id).OrderBy(x => x.Day))
            {
                await stockService.CreateManualAsync(mat.Id, StockMovementType.Deduct,
                    -Math.Round(d.Total, 2),
                    "Seed: tiêu hao theo đơn hàng (demo)", staffId,
                    d.Day.AddHours(21), ct); // end-of-service timestamp
            }
        }

        logger.LogInformation("DemoInventorySeeder: {Bom} BOM lines, {Mat} materials stocked.",
            await db.BomLines.CountAsync(ct), materials.Count);
    }
}
