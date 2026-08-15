using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Seeds semantic recipes and opening inventory without creating operational history.</summary>
public sealed class PresentationInventorySeeder(
    ApplicationDbContext db,
    IDateTimeProvider clock,
    IStockMovementService stockMovementService)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        DateTime now = clock.UtcNow;
        await SeedMaterialsAsync(now, ct);
        await SeedConversionsAsync(now, ct);
        await SeedBomAsync(now, ct);
        await SeedOpeningInventoryAsync(now, ct);
    }

    private async Task SeedMaterialsAsync(DateTime now, CancellationToken ct)
    {
        Dictionary<string, Uom> uoms = await db.Uoms.ToDictionaryAsync(x => x.Code, ct);
        Dictionary<string, Category> categories = await db.Categories.ToDictionaryAsync(x => x.Code, ct);

        foreach (PresentationSeedCatalog.MaterialSpec spec in PresentationSeedCatalog.Materials)
        {
            Uom uom = uoms[spec.BaseUomCode];
            Category category = categories[spec.CategoryCode];
            Item? item = await db.Items.SingleOrDefaultAsync(x => x.Code == spec.Code, ct);
            if (item is null)
            {
                item = new Item
                {
                    Code = spec.Code,
                    Name = spec.Name,
                    BaseUomId = uom.Id,
                    VatPercent = 0m,
                    IsStockable = true,
                    HasRecipe = false,
                    PrepMinutes = 0,
                    KitchenStationId = null,
                    LowStockThreshold = spec.LowStockThreshold,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                item.ItemCategories.Add(new ItemCategory
                {
                    CategoryId = category.Id,
                    IsMain = true,
                    CreatedAt = now
                });
                db.Items.Add(item);
                await db.SaveChangesAsync(ct);
                continue;
            }

            VerifyMaterial(item, spec, uom.Id);
            List<ItemCategory> links = await db.ItemCategories
                .Where(x => x.ItemId == item.Id).ToListAsync(ct);
            if (links.Count != 1 || !links[0].IsMain || links[0].CategoryId != category.Id)
            {
                throw PresentationSeedGuard.Conflict(
                    $"Material '{spec.Code}' must have exactly one main category '{spec.CategoryCode}'.");
            }
        }

        foreach (PresentationSeedCatalog.DirectStockSpec stock in PresentationSeedCatalog.DirectStockItems)
        {
            Item item = await db.Items.SingleAsync(x => x.Code == stock.ItemCode, ct);
            if (!item.IsStockable || item.HasRecipe)
            {
                throw PresentationSeedGuard.Conflict(
                    $"Direct-stock item '{stock.ItemCode}' must be stockable and recipe-free.");
            }

            item.LowStockThreshold = stock.LowStockThreshold;
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedConversionsAsync(DateTime now, CancellationToken ct)
    {
        Dictionary<string, int> uoms = await db.Uoms.ToDictionaryAsync(x => x.Code, x => x.Id, ct);
        string[] materialCodes = PresentationSeedCatalog.Materials.Select(x => x.Code).ToArray();
        Dictionary<string, Item> materials = await db.Items
            .Where(x => materialCodes.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, ct);

        foreach (PresentationSeedCatalog.MaterialSpec spec in PresentationSeedCatalog.Materials)
        {
            string? conversionCode = spec.BaseUomCode switch
            {
                "kg" => "g",
                "l" => "ml",
                _ => null
            };
            if (conversionCode is null)
            {
                continue;
            }

            Item item = materials[spec.Code];
            int conversionUomId = uoms[conversionCode];
            ItemUomConversion? conversion = await db.ItemUomConversions.SingleOrDefaultAsync(
                x => x.ItemId == item.Id && x.UomId == conversionUomId, ct);
            if (conversion is null)
            {
                db.ItemUomConversions.Add(new ItemUomConversion
                {
                    ItemId = item.Id,
                    UomId = conversionUomId,
                    FactorToBase = 0.001m,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(conversion.FactorToBase, 0.001m,
                nameof(ItemUomConversion), $"{spec.Code}/{conversionCode}", nameof(conversion.FactorToBase));
            PresentationSeedGuard.Equal(conversion.IsActive, true,
                nameof(ItemUomConversion), $"{spec.Code}/{conversionCode}", nameof(conversion.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedBomAsync(DateTime now, CancellationToken ct)
    {
        string[] allCodes = PresentationSeedCatalog.SellableItems.Select(x => x.Code)
            .Concat(PresentationSeedCatalog.Materials.Select(x => x.Code))
            .Distinct()
            .ToArray();
        Dictionary<string, Item> items = await db.Items.Where(x => allCodes.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, ct);
        Dictionary<string, int> uoms = await db.Uoms.ToDictionaryAsync(x => x.Code, x => x.Id, ct);

        foreach (PresentationSeedCatalog.BomSpec spec in PresentationSeedCatalog.BomLines)
        {
            Item sellable = items[spec.SellableItemCode];
            Item material = items[spec.MaterialCode];
            int uomId = uoms[spec.UomCode];
            BomLine? line = await db.BomLines.SingleOrDefaultAsync(
                x => x.SellableItemId == sellable.Id && x.MaterialItemId == material.Id, ct);
            if (line is null)
            {
                db.BomLines.Add(new BomLine
                {
                    SellableItemId = sellable.Id,
                    MaterialItemId = material.Id,
                    Quantity = spec.Quantity,
                    UomId = uomId,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                });
                continue;
            }

            PresentationSeedGuard.Equal(line.Quantity, spec.Quantity,
                nameof(BomLine), $"{spec.SellableItemCode}/{spec.MaterialCode}", nameof(line.Quantity));
            PresentationSeedGuard.Equal(line.UomId, uomId,
                nameof(BomLine), $"{spec.SellableItemCode}/{spec.MaterialCode}", nameof(line.UomId));
            PresentationSeedGuard.Equal(line.IsActive, true,
                nameof(BomLine), $"{spec.SellableItemCode}/{spec.MaterialCode}", nameof(line.IsActive));
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedOpeningInventoryAsync(DateTime now, CancellationToken ct)
    {
        int staffId = await db.StaffAccounts.OrderBy(x => x.Id).Select(x => x.Id).FirstAsync(ct);
        string[] stockCodes = PresentationSeedCatalog.Materials.Select(x => x.Code)
            .Concat(PresentationSeedCatalog.DirectStockItems.Select(x => x.ItemCode))
            .ToArray();
        Dictionary<string, int> itemIds = await db.Items.Where(x => stockCodes.Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, x => x.Id, ct);

        foreach (PresentationSeedCatalog.MaterialSpec spec in PresentationSeedCatalog.Materials)
        {
            await SeedOpeningMovementIfEmptyAsync(
                itemIds[spec.Code], spec.Code, spec.OpeningQuantity, staffId, now, ct);
        }

        foreach (PresentationSeedCatalog.DirectStockSpec spec in PresentationSeedCatalog.DirectStockItems)
        {
            await SeedOpeningMovementIfEmptyAsync(
                itemIds[spec.ItemCode], spec.ItemCode, spec.OpeningQuantity, staffId, now, ct);
        }
    }

    private async Task SeedOpeningMovementIfEmptyAsync(
        int itemId,
        string code,
        decimal quantity,
        int staffId,
        DateTime now,
        CancellationToken ct)
    {
        bool hasMovement = await db.StockMovements.AnyAsync(x => x.ItemId == itemId, ct);
        if (hasMovement)
        {
            return;
        }

        await stockMovementService.CreateManualAsync(
            itemId,
            StockMovementType.StockIn,
            quantity,
            $"Tồn đầu kỳ bộ dữ liệu trình diễn: {code}",
            staffId,
            now,
            ct);
    }

    private static void VerifyMaterial(
        Item item,
        PresentationSeedCatalog.MaterialSpec spec,
        int baseUomId)
    {
        PresentationSeedGuard.Equal(item.Name, spec.Name,
            nameof(Item), spec.Code, nameof(item.Name));
        PresentationSeedGuard.Equal(item.BaseUomId, baseUomId,
            nameof(Item), spec.Code, nameof(item.BaseUomId));
        PresentationSeedGuard.Equal(item.IsStockable, true,
            nameof(Item), spec.Code, nameof(item.IsStockable));
        PresentationSeedGuard.Equal(item.HasRecipe, false,
            nameof(Item), spec.Code, nameof(item.HasRecipe));
        PresentationSeedGuard.Equal(item.KitchenStationId, null,
            nameof(Item), spec.Code, nameof(item.KitchenStationId));
        PresentationSeedGuard.Equal(item.LowStockThreshold, spec.LowStockThreshold,
            nameof(Item), spec.Code, nameof(item.LowStockThreshold));
        PresentationSeedGuard.Equal(item.IsActive, true,
            nameof(Item), spec.Code, nameof(item.IsActive));
    }
}
