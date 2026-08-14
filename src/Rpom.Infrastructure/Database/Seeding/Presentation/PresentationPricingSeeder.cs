using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Seeds the single baseline price column and automatic discounts used by the sale flow.</summary>
public sealed class PresentationPricingSeeder(
    ApplicationDbContext db,
    IDateTimeProvider clock)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        DateTime now = clock.UtcNow;
        PriceVariant variant = await SeedPriceTableAsync(now, ct);
        await SeedPriceEntriesAsync(variant.Id, now, ct);
        await SeedDiscountsAsync(now, ct);
    }

    private async Task<PriceVariant> SeedPriceTableAsync(DateTime now, CancellationToken ct)
    {
        PriceTable? table = await db.PriceTables
            .Include(x => x.PriceVariants)
            .SingleOrDefaultAsync(x => x.Code == "PT-NIEM-YET", ct);
        if (table is null)
        {
            table = new PriceTable
            {
                Code = "PT-NIEM-YET",
                Name = "Bảng giá niêm yết nhà hàng",
                Description = "Bảng giá nền dùng cho vận hành và trình diễn hệ thống",
                BeginDate = new DateOnly(2026, 1, 1),
                EndDate = null,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.PriceTables.Add(table);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            PresentationSeedGuard.Equal(table.Name, "Bảng giá niêm yết nhà hàng",
                nameof(PriceTable), table.Code, nameof(table.Name));
            PresentationSeedGuard.Equal(table.BeginDate, new DateOnly(2026, 1, 1),
                nameof(PriceTable), table.Code, nameof(table.BeginDate));
            PresentationSeedGuard.Equal(table.EndDate, null,
                nameof(PriceTable), table.Code, nameof(table.EndDate));
            PresentationSeedGuard.Equal(table.IsActive, true,
                nameof(PriceTable), table.Code, nameof(table.IsActive));
        }

        PriceVariant? variant = await db.PriceVariants.SingleOrDefaultAsync(
            x => x.PriceTableId == table.Id && x.Code == "PV-NIEM-YET", ct);
        if (variant is null)
        {
            variant = new PriceVariant
            {
                PriceTableId = table.Id,
                Code = "PV-NIEM-YET",
                Name = "Giá niêm yết",
                Description = "Giá bán mặc định áp dụng toàn nhà hàng",
                AppliesToAllAreas = true,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.PriceVariants.Add(variant);
            await db.SaveChangesAsync(ct);
        }
        else
        {
            PresentationSeedGuard.Equal(variant.Name, "Giá niêm yết",
                nameof(PriceVariant), variant.Code, nameof(variant.Name));
            PresentationSeedGuard.Equal(variant.BeginTime, null,
                nameof(PriceVariant), variant.Code, nameof(variant.BeginTime));
            PresentationSeedGuard.Equal(variant.EndTime, null,
                nameof(PriceVariant), variant.Code, nameof(variant.EndTime));
            PresentationSeedGuard.Equal(variant.DayMask, null,
                nameof(PriceVariant), variant.Code, nameof(variant.DayMask));
            PresentationSeedGuard.Equal(variant.AppliesToAllAreas, true,
                nameof(PriceVariant), variant.Code, nameof(variant.AppliesToAllAreas));
            PresentationSeedGuard.Equal(variant.IsActive, true,
                nameof(PriceVariant), variant.Code, nameof(variant.IsActive));
        }

        List<string> unexpected = await db.PriceVariants
            .Where(x => x.PriceTableId == table.Id && x.Code != "PV-NIEM-YET")
            .Select(x => x.Code)
            .ToListAsync(ct);
        if (unexpected.Count != 0)
        {
            throw PresentationSeedGuard.Conflict(
                $"PriceTable 'PT-NIEM-YET' contains unexpected variants: {string.Join(", ", unexpected)}.");
        }

        return variant;
    }

    private async Task SeedPriceEntriesAsync(int variantId, DateTime now, CancellationToken ct)
    {
        Dictionary<string, Item> items = await db.Items
            .Where(x => PresentationSeedCatalog.SellableItems.Select(y => y.Code).Contains(x.Code))
            .ToDictionaryAsync(x => x.Code, ct);
        Dictionary<int, PriceEntry> existing = await db.PriceEntries
            .Where(x => x.PriceVariantId == variantId)
            .ToDictionaryAsync(x => x.ItemId, ct);

        foreach (PresentationSeedCatalog.SellableItemSpec spec in PresentationSeedCatalog.SellableItems)
        {
            Item item = items[spec.Code];
            if (existing.TryGetValue(item.Id, out PriceEntry? entry))
            {
                PresentationSeedGuard.Equal(entry.Price, spec.Price,
                    nameof(PriceEntry), $"PV-NIEM-YET/{spec.Code}", nameof(entry.Price));
                PresentationSeedGuard.Equal(entry.IsVatIncluded, false,
                    nameof(PriceEntry), $"PV-NIEM-YET/{spec.Code}", nameof(entry.IsVatIncluded));
                continue;
            }

            db.PriceEntries.Add(new PriceEntry
            {
                PriceVariantId = variantId,
                ItemId = item.Id,
                Price = spec.Price,
                IsVatIncluded = false,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task SeedDiscountsAsync(DateTime now, CancellationToken ct)
    {
        await SeedDiscountAsync(
            "GIAM10",
            "Giảm giá theo giá trị hóa đơn",
            "Tự động giảm 10% từ 200.000đ và 15% từ 500.000đ",
            now,
            [
                new DiscountTier(200_000m, DiscountApplyType.Percent, 10m, 1),
                new DiscountTier(500_000m, DiscountApplyType.Percent, 15m, 2)
            ],
            ct);

        await SeedDiscountAsync(
            "GIAM100",
            "Giảm 100.000đ cho hóa đơn từ 1 triệu",
            "Tự động giảm cố định 100.000đ khi hóa đơn đạt 1.000.000đ",
            now,
            [new DiscountTier(1_000_000m, DiscountApplyType.Fixed, 100_000m, 1)],
            ct);
    }

    private async Task SeedDiscountAsync(
        string code,
        string name,
        string description,
        DateTime now,
        IReadOnlyList<DiscountTier> tiers,
        CancellationToken ct)
    {
        DiscountPolicy? policy = await db.DiscountPolicies
            .Include(x => x.Conditions)
            .SingleOrDefaultAsync(x => x.Code == code, ct);
        if (policy is null)
        {
            policy = new DiscountPolicy
            {
                Code = code,
                Name = name,
                Description = description,
                DiscountType = DiscountType.TicketThreshold,
                IsAutoApply = true,
                DaysOfWeek = null,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            foreach (DiscountTier tier in tiers)
            {
                policy.Conditions.Add(ToCondition(policy, tier, now));
            }

            db.DiscountPolicies.Add(policy);
            await db.SaveChangesAsync(ct);
            return;
        }

        PresentationSeedGuard.Equal(policy.Name, name,
            nameof(DiscountPolicy), code, nameof(policy.Name));
        PresentationSeedGuard.Equal(policy.DiscountType, DiscountType.TicketThreshold,
            nameof(DiscountPolicy), code, nameof(policy.DiscountType));
        PresentationSeedGuard.Equal(policy.IsAutoApply, true,
            nameof(DiscountPolicy), code, nameof(policy.IsAutoApply));
        PresentationSeedGuard.Equal(policy.DaysOfWeek, null,
            nameof(DiscountPolicy), code, nameof(policy.DaysOfWeek));
        PresentationSeedGuard.Equal(policy.IsActive, true,
            nameof(DiscountPolicy), code, nameof(policy.IsActive));

        List<DiscountPolicyCondition> conditions = policy.Conditions
            .OrderBy(x => x.DisplayOrder).ToList();
        if (conditions.Count != tiers.Count)
        {
            throw PresentationSeedGuard.Conflict(
                $"DiscountPolicy '{code}' has {conditions.Count} conditions, expected {tiers.Count}.");
        }

        for (int index = 0; index < tiers.Count; index++)
        {
            DiscountPolicyCondition condition = conditions[index];
            DiscountTier tier = tiers[index];
            PresentationSeedGuard.Equal(condition.ThresholdAmount, (decimal?)tier.Threshold,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.ThresholdAmount));
            PresentationSeedGuard.Equal(condition.ItemId, null,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.ItemId));
            PresentationSeedGuard.Equal(condition.QuantityThreshold, null,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.QuantityThreshold));
            PresentationSeedGuard.Equal(condition.AreaId, null,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.AreaId));
            PresentationSeedGuard.Equal(condition.ApplyType, tier.ApplyType,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.ApplyType));
            PresentationSeedGuard.Equal(condition.DiscountValue, tier.Value,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.DiscountValue));
            PresentationSeedGuard.Equal(condition.DisplayOrder, tier.DisplayOrder,
                nameof(DiscountPolicyCondition), $"{code}/{tier.DisplayOrder}", nameof(condition.DisplayOrder));
        }
    }

    private static DiscountPolicyCondition ToCondition(
        DiscountPolicy policy,
        DiscountTier tier,
        DateTime now) => new()
        {
            DiscountPolicy = policy,
            ThresholdAmount = tier.Threshold,
            ApplyType = tier.ApplyType,
            DiscountValue = tier.Value,
            DisplayOrder = tier.DisplayOrder,
            CreatedAt = now,
            UpdatedAt = now
        };

    private sealed record DiscountTier(
        decimal Threshold,
        string ApplyType,
        decimal Value,
        short DisplayOrder);
}
