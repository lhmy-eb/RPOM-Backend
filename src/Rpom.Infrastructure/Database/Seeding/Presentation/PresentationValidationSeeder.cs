using Microsoft.EntityFrameworkCore;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Fail-fast checks that protect fixed ATC identities and the approved demo boundaries.</summary>
public sealed class PresentationValidationSeeder(ApplicationDbContext db)
{
    public async Task ValidatePreflightAsync(CancellationToken ct = default)
    {
        int[] ids = PresentationSeedCatalog.SellableItems.Select(x => x.Id).ToArray();
        string[] codes = PresentationSeedCatalog.SellableItems.Select(x => x.Code).ToArray();
        var existing = await db.Items
            .Where(x => ids.Contains(x.Id) || codes.Contains(x.Code))
            .Select(x => new { x.Id, x.Code })
            .ToListAsync(ct);

        foreach (PresentationSeedCatalog.SellableItemSpec spec in PresentationSeedCatalog.SellableItems)
        {
            var byId = existing.SingleOrDefault(x => x.Id == spec.Id);
            if (byId is not null && byId.Code != spec.Code)
            {
                throw PresentationSeedGuard.Conflict(
                    $"Item ID {spec.Id} is occupied by '{byId.Code}', expected '{spec.Code}'.");
            }

            var byCode = existing.SingleOrDefault(x => x.Code == spec.Code);
            if (byCode is not null && byCode.Id != spec.Id)
            {
                throw PresentationSeedGuard.Conflict(
                    $"Item '{spec.Code}' has ID {byCode.Id}, expected fixed ID {spec.Id}.");
            }
        }
    }

    public async Task ValidatePostflightAsync(CancellationToken ct = default)
    {
        string[] sellableCodes = PresentationSeedCatalog.SellableItems.Select(x => x.Code).ToArray();
        int requiredCount = await db.Items.CountAsync(x => sellableCodes.Contains(x.Code), ct);
        if (requiredCount != PresentationSeedCatalog.SellableItems.Count)
        {
            throw PresentationSeedGuard.Conflict(
                $"Sellable catalog has {requiredCount} required items, expected {PresentationSeedCatalog.SellableItems.Count}.");
        }

        int[] atcIds = PresentationSeedCatalog.AtcItemIds.ToArray();
        int atcAtBn = await db.Items.CountAsync(
            x => atcIds.Contains(x.Id) && x.KitchenStation != null && x.KitchenStation.Code == "BN", ct);
        if (atcAtBn != atcIds.Length)
        {
            throw PresentationSeedGuard.Conflict("Every ATC item must route exclusively to station 'BN'.");
        }

        bool nonAtcAtBn = await db.Items.AnyAsync(
            x => sellableCodes.Contains(x.Code)
                 && !atcIds.Contains(x.Id)
                 && x.KitchenStation != null
                 && x.KitchenStation.Code == "BN", ct);
        if (nonAtcAtBn)
        {
            throw PresentationSeedGuard.Conflict("Non-ATC presentation items must not route to station 'BN'.");
        }

        int tableCount = await db.Tables.CountAsync(
            x => x.Area.Counter.Name == "Quầy Trung Tâm" || x.Area.Counter.Name == "Quầy Sân Vườn", ct);
        if (tableCount != 23)
        {
            throw PresentationSeedGuard.Conflict($"Presentation counters contain {tableCount} tables, expected 23.");
        }

        int? variantId = await db.PriceVariants.Where(x => x.Code == "PV-NIEM-YET")
            .Select(x => (int?)x.Id).SingleOrDefaultAsync(ct);
        int priceCount = variantId is null
            ? 0
            : await db.PriceEntries.CountAsync(x => x.PriceVariantId == variantId.Value, ct);
        if (priceCount != PresentationSeedCatalog.SellableItems.Count)
        {
            throw PresentationSeedGuard.Conflict(
                $"Variant 'PV-NIEM-YET' has {priceCount} prices, expected {PresentationSeedCatalog.SellableItems.Count}.");
        }

        string[] materialCodes = PresentationSeedCatalog.Materials.Select(x => x.Code).ToArray();
        int materialCount = await db.Items.CountAsync(x => materialCodes.Contains(x.Code), ct);
        if (materialCount != materialCodes.Length)
        {
            throw PresentationSeedGuard.Conflict(
                $"Material catalog has {materialCount} required items, expected {materialCodes.Length}.");
        }

        int activeBomCount = await db.BomLines.CountAsync(x => x.IsActive, ct);
        if (activeBomCount != PresentationSeedCatalog.BomLines.Count)
        {
            throw PresentationSeedGuard.Conflict(
                $"Active BOM has {activeBomCount} rows, expected {PresentationSeedCatalog.BomLines.Count}.");
        }

        bool stageObjectsExist = await db.PriceVariants.AnyAsync(x => x.Code == "PV-VIP-UUDAI", ct)
                                 || await db.ChoiceCategories.AnyAsync(
                                     x => x.Name == "Chọn nước dùng kèm", ct)
                                 || await db.DiscountPolicies.AnyAsync(x => x.Code == "UUDAI_VIP5", ct);
        int comboId = await db.Items.Where(x => x.Code == "CB_TRUA_VAN_PHONG")
            .Select(x => x.Id).SingleAsync(ct);
        stageObjectsExist |= await db.SetMenus.AnyAsync(x => x.ItemId == comboId, ct);
        if (stageObjectsExist)
        {
            throw PresentationSeedGuard.Conflict(
                "Live-demo pricing, discount, choice or set-menu objects already exist. " +
                "Presentation baseline must run only before those steps are performed.");
        }
    }
}
