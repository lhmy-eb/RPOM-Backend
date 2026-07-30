using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Clock;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Idempotent seeder for all pricing and discount demo data.
///     Tables owned: PriceTables, PriceVariants, PriceVariantAreas, PriceEntries, DiscountPolicies.
///     <para>
///         Reads items from DB (seeded by DemoMenuSeeder). Uses FirstOrDefaultAsync to look up
///         item IDs by category code. Does NOT create items.
///     </para>
///     <para>
///         R4: DayMask bitmask — bit0=Mon...bit6=Sun, null=all days.
///             At most one unbounded variant per table.
///             PriceEntry.UnitPrice (Price) is ALWAYS pre-VAT.
///         R5: TICKET_THRESHOLD → ThresholdAmount&gt;0, ItemId=null, QuantityThreshold=null.
///             QUANTITY_ITEM → ItemId set, QuantityThreshold&gt;0, ThresholdAmount=null.
///             ApplyType PERCENT value ∈ [0,100].
///         R12: Per-row guard on natural key, never AnyAsync() on whole table.
///     </para>
/// </summary>
public sealed class DemoPricingSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<DemoPricingSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime now = clock.UtcNow;

        await SeedPricingAsync(db, now, ct);
        await SeedDiscountPoliciesAsync(db, now, ct);

        logger.LogInformation("DemoPricingSeeder finished.");
    }

    // ─── Pricing ──────────────────────────────────────────────────────────────

    /// <summary>Base pre-VAT price (VND) per leaf category — varied per item below.</summary>
    private static readonly Dictionary<string, decimal> BasePriceByCategory = new()
    {
        ["KV_GOI"]     = 55_000m,  ["KV_CHIEN"]  = 45_000m, ["KV_CUON"]   = 50_000m,
        ["MC_COM"]     = 55_000m,  ["MC_PHO"]    = 55_000m, ["MC_MI"]     = 50_000m,
        ["LN_LAU"]     = 269_000m, ["LN_NUONG"]  = 95_000m,
        ["HS_TOM"]     = 159_000m, ["HS_CUA"]    = 299_000m, ["HS_CA"]    = 129_000m,
        ["MCH_CHAY"]   = 55_000m,
        ["TM_CHE"]     = 29_000m,  ["TM_BANH"]   = 35_000m,
        ["DOUONG_BIA"] = 22_000m,  ["DOUONG_NGOT"] = 15_000m,
        ["DU_CAPHE"]   = 35_000m,  ["DU_TRA"]    = 45_000m,
        ["CB_SET"]     = 120_000m,
    };

    private static decimal RoundThousand(decimal v) =>
        Math.Round(v / 1000m, 0, MidpointRounding.AwayFromZero) * 1000m;

    /// <summary>
    ///     Seeds 1 PriceTable with 3 PriceVariants (default, happy-hour 14-17h, VIP-area +20%)
    ///     and PriceEntries for every sellable item under HANG_BAN.
    ///     R12: per-row guard on natural key (Code for table/variant, VariantId+ItemId for entries).
    /// </summary>
    private static async Task SeedPricingAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        Area? vipArea = await db.Areas.FirstOrDefaultAsync(a => a.Name == "Khu VIP", ct);

        // PriceTable — natural key: Code
        PriceTable? table = await db.PriceTables.FirstOrDefaultAsync(t => t.Code == "PT-DEFAULT", ct);
        if (table is null)
        {
            table = new PriceTable
            {
                Code        = "PT-DEFAULT",
                Name        = "Bảng giá nhà hàng",
                Description = "Seed tự động — giá gốc + happy hour + khu VIP",
                BeginDate   = new DateOnly(2024, 1, 1),
                EndDate     = null,
                IsActive    = true,
                CreatedAt   = now,
                UpdatedAt   = now,
            };
            db.PriceTables.Add(table);
            await db.SaveChangesAsync(ct);
        }

        // PriceVariants — natural key: (PriceTableId, Code).
        // R4: at most one unbounded variant per table; vDefault has no time/day restriction.
        PriceVariant? vDefault = await db.PriceVariants.FirstOrDefaultAsync(
            v => v.PriceTableId == table.Id && v.Code == "PV-DEFAULT", ct);
        if (vDefault is null)
        {
            vDefault = new PriceVariant
            {
                PriceTableId      = table.Id,
                Code              = "PV-DEFAULT",
                Name              = "Giá cơ bản",
                AppliesToAllAreas = true,
                IsActive          = true,
                CreatedAt         = now,
                UpdatedAt         = now,
            };
            db.PriceVariants.Add(vDefault);
        }

        PriceVariant? vHappy = await db.PriceVariants.FirstOrDefaultAsync(
            v => v.PriceTableId == table.Id && v.Code == "PV-HAPPY", ct);
        if (vHappy is null)
        {
            vHappy = new PriceVariant
            {
                PriceTableId      = table.Id,
                Code              = "PV-HAPPY",
                Name              = "Happy Hour 14h-17h",
                BeginTime         = new TimeOnly(14, 0),
                EndTime           = new TimeOnly(17, 0),
                AppliesToAllAreas = true,
                IsActive          = true,
                CreatedAt         = now,
                UpdatedAt         = now,
            };
            db.PriceVariants.Add(vHappy);
        }

        PriceVariant? vVip = await db.PriceVariants.FirstOrDefaultAsync(
            v => v.PriceTableId == table.Id && v.Code == "PV-VIP", ct);
        if (vVip is null)
        {
            vVip = new PriceVariant
            {
                PriceTableId      = table.Id,
                Code              = "PV-VIP",
                Name              = "Giá khu VIP",
                AppliesToAllAreas = false,
                IsActive          = true,
                CreatedAt         = now,
                UpdatedAt         = now,
            };
            db.PriceVariants.Add(vVip);
        }

        await db.SaveChangesAsync(ct);

        // PriceVariantArea — only for VIP variant, natural key: (PriceVariantId, AreaId)
        if (vipArea is not null)
        {
            bool vipAreaExists = await db.PriceVariantAreas.AnyAsync(
                pva => pva.PriceVariantId == vVip.Id && pva.AreaId == vipArea.Id, ct);
            if (!vipAreaExists)
            {
                db.PriceVariantAreas.Add(new PriceVariantArea
                {
                    PriceVariantId = vVip.Id,
                    AreaId         = vipArea.Id,
                    CreatedAt      = now,
                });
                await db.SaveChangesAsync(ct);
            }
        }

        // All sellable items under HANG_BAN (combos are priced by DemoSetMenuSeeder).
        Category? hangBan = await db.Categories.FirstOrDefaultAsync(c => c.Code == "HANG_BAN", ct);
        if (hangBan is null) return;

        List<int> hangBanCatIds = await db.Categories
            .Where(c => c.Path.Contains($"{hangBan.Id};") || c.Id == hangBan.Id)
            .Select(c => c.Id)
            .ToListAsync(ct);

        // Map each sellable item to its MAIN category code to look up a base price.
        var rows = await db.ItemCategories
            .Where(ic => ic.IsMain && hangBanCatIds.Contains(ic.CategoryId))
            .Select(ic => new { ic.ItemId, ic.Category.Code })
            .ToListAsync(ct);

        // Collect all (variantId, itemId) pairs already in DB for batch idempotency check.
        var existingVariantIds = new[] { vDefault.Id, vHappy.Id, vVip.Id };
        var existingEntries = await db.PriceEntries
            .Where(pe => existingVariantIds.Contains(pe.PriceVariantId))
            .Select(pe => new { pe.PriceVariantId, pe.ItemId })
            .ToListAsync(ct);
        var existingSet = existingEntries
            .Select(e => (e.PriceVariantId, e.ItemId))
            .ToHashSet();

        foreach (var r in rows)
        {
            if (!BasePriceByCategory.TryGetValue(r.Code, out decimal baseP))
                continue;

            // Deterministic per-item variation so the menu isn't flat.
            decimal price = baseP + (r.ItemId % 5) * 5_000m;
            // Drinks (cà phê, trà) are commonly quoted VAT-included; demo both code paths.
            // R5: PriceEntry.Price is ALWAYS pre-VAT regardless of IsVatIncluded flag.
            bool vatIncluded = r.Code is "DU_CAPHE" or "DU_TRA";

            if (!existingSet.Contains((vDefault.Id, r.ItemId)))
            {
                db.PriceEntries.Add(new PriceEntry
                {
                    PriceVariantId = vDefault.Id,
                    ItemId         = r.ItemId,
                    Price          = price,
                    IsVatIncluded  = vatIncluded,
                    CreatedAt      = now,
                    UpdatedAt      = now,
                });
            }

            if (!existingSet.Contains((vHappy.Id, r.ItemId)))
            {
                db.PriceEntries.Add(new PriceEntry
                {
                    PriceVariantId = vHappy.Id,
                    ItemId         = r.ItemId,
                    Price          = RoundThousand(price * 0.85m),
                    IsVatIncluded  = vatIncluded,
                    CreatedAt      = now,
                    UpdatedAt      = now,
                });
            }

            if (!existingSet.Contains((vVip.Id, r.ItemId)))
            {
                db.PriceEntries.Add(new PriceEntry
                {
                    PriceVariantId = vVip.Id,
                    ItemId         = r.ItemId,
                    Price          = RoundThousand(price * 1.20m),
                    IsVatIncluded  = vatIncluded,
                    CreatedAt      = now,
                    UpdatedAt      = now,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // ─── Discount Policies ────────────────────────────────────────────────────

    /// <summary>
    ///     Seeds 5 discount policies:
    ///     1. GIAM10   — TICKET_THRESHOLD, bill ≥ 200k → 10% (auto)
    ///     2. GIAM_BIA — QUANTITY_ITEM, 5 bia → 20% (manual)
    ///     3. GIAM100  — TICKET_THRESHOLD, bill ≥ 1M → 100k fixed (auto)
    ///     4. GIAM_PHO — QUANTITY_ITEM, 3 Phở → 30k fixed (manual)
    ///     5. GIAM_TUAN — TICKET_THRESHOLD, bill ≥ 500k → 5%, Mon-Fri (manual)
    ///     R5: TICKET_THRESHOLD → ThresholdAmount&gt;0, ItemId=null, QuantityThreshold=null.
    ///         QUANTITY_ITEM → ItemId set, QuantityThreshold&gt;0, ThresholdAmount=null.
    ///         ApplyType PERCENT → DiscountValue ∈ [0,100].
    ///     R12: per-row guard on natural key (Code).
    /// </summary>
    private static async Task SeedDiscountPoliciesAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        // Policy 1: TICKET_THRESHOLD — bill ≥ 200k → 10% (auto, tiered with 500k → 15%)
        await SeedDiscountPolicyIfMissingAsync(db, "GIAM10", now, ct, p =>
        {
            p.Name         = "Bill trên 200k giảm 10%";
            p.Description  = "Tự động áp dụng khi bill ≥ 200.000đ";
            p.DiscountType = DiscountType.TicketThreshold;
            p.IsAutoApply  = true;
            p.DaysOfWeek   = null;

            p.Conditions.Add(new DiscountPolicyCondition
            {
                DiscountPolicy   = p,
                ThresholdAmount  = 200_000m,
                AreaId           = null,
                ApplyType        = DiscountApplyType.Percent,
                DiscountValue    = 10m,
                DisplayOrder     = 1,
                CreatedAt        = now,
                UpdatedAt        = now,
            });
            p.Conditions.Add(new DiscountPolicyCondition
            {
                DiscountPolicy   = p,
                ThresholdAmount  = 500_000m,
                AreaId           = null,
                ApplyType        = DiscountApplyType.Percent,
                DiscountValue    = 15m,
                DisplayOrder     = 2,
                CreatedAt        = now,
                UpdatedAt        = now,
            });
        });

        // Policy 2: QUANTITY_ITEM — 5 bia → 20% (manual)
        Item? biaItem = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "DOUONG_BIA"))
            .OrderBy(i => i.Id)
            .FirstOrDefaultAsync(ct);
        if (biaItem is not null)
        {
            await SeedDiscountPolicyIfMissingAsync(db, "GIAM_BIA", now, ct, p =>
            {
                p.Name         = "Mua 5 bia giảm 20%";
                p.Description  = "Khách mua ≥ 5 Heineken → giảm 20% tiền bia";
                p.DiscountType = DiscountType.QuantityItem;
                p.IsAutoApply  = false;
                p.DaysOfWeek   = null;

                p.Conditions.Add(new DiscountPolicyCondition
                {
                    DiscountPolicy    = p,
                    ItemId            = biaItem.Id,
                    QuantityThreshold = 5m,
                    AreaId            = null,
                    ApplyType         = DiscountApplyType.Percent,
                    DiscountValue     = 20m,
                    DisplayOrder      = 1,
                    CreatedAt         = now,
                    UpdatedAt         = now,
                });
            });
        }

        // Policy 3: TICKET_THRESHOLD — bill ≥ 1,000k → 100k fixed (auto)
        await SeedDiscountPolicyIfMissingAsync(db, "GIAM100", now, ct, p =>
        {
            p.Name         = "Bill trên 1 triệu giảm 100k";
            p.Description  = "Tự động áp dụng khi bill ≥ 1.000.000đ — giảm thẳng 100.000đ";
            p.DiscountType = DiscountType.TicketThreshold;
            p.IsAutoApply  = true;
            p.DaysOfWeek   = null;

            p.Conditions.Add(new DiscountPolicyCondition
            {
                DiscountPolicy   = p,
                ThresholdAmount  = 1_000_000m,
                AreaId           = null,
                ApplyType        = DiscountApplyType.Fixed,
                DiscountValue    = 100_000m,
                DisplayOrder     = 1,
                CreatedAt        = now,
                UpdatedAt        = now,
            });
        });

        // Policy 4: QUANTITY_ITEM — 3 Phở → 30k fixed (manual)
        Item? phoItem = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "MC_PHO"))
            .OrderBy(i => i.Id)
            .FirstOrDefaultAsync(ct);
        if (phoItem is not null)
        {
            await SeedDiscountPolicyIfMissingAsync(db, "GIAM_PHO", now, ct, p =>
            {
                p.Name         = "Mua 3 Phở giảm 30k";
                p.Description  = "Khách mua ≥ 3 Phở bò tái → giảm 30.000đ tiền phở";
                p.DiscountType = DiscountType.QuantityItem;
                p.IsAutoApply  = false;
                p.DaysOfWeek   = null;

                p.Conditions.Add(new DiscountPolicyCondition
                {
                    DiscountPolicy    = p,
                    ItemId            = phoItem.Id,
                    QuantityThreshold = 3m,
                    AreaId            = null,
                    ApplyType         = DiscountApplyType.Fixed,
                    DiscountValue     = 30_000m,
                    DisplayOrder      = 1,
                    CreatedAt         = now,
                    UpdatedAt         = now,
                });
            });
        }

        // Policy 5: TICKET_THRESHOLD — bill ≥ 500k, Mon-Fri, 5% (manual)
        await SeedDiscountPolicyIfMissingAsync(db, "GIAM_TUAN", now, ct, p =>
        {
            p.Name         = "Bill 500k giảm 5% (T2-T6)";
            p.Description  = "Áp dụng tay, bill ≥ 500k vào thứ 2-6 → giảm 5%";
            p.DiscountType = DiscountType.TicketThreshold;
            p.IsAutoApply  = false;
            p.DaysOfWeek   = "1,2,3,4,5"; // Mon-Fri

            p.Conditions.Add(new DiscountPolicyCondition
            {
                DiscountPolicy   = p,
                ThresholdAmount  = 500_000m,
                AreaId           = null,
                ApplyType        = DiscountApplyType.Percent,
                DiscountValue    = 5m,
                DisplayOrder     = 1,
                CreatedAt        = now,
                UpdatedAt        = now,
            });
        });
    }

    /// <summary>
    ///     Idempotent helper: skip if a DiscountPolicy with the given Code already exists (R12).
    ///     Otherwise build via <paramref name="configure"/> and save.
    /// </summary>
    private static async Task SeedDiscountPolicyIfMissingAsync(
        ApplicationDbContext db,
        string code,
        DateTime now,
        CancellationToken ct,
        Action<DiscountPolicy> configure)
    {
        bool exists = await db.DiscountPolicies.AnyAsync(dp => dp.Code == code, ct);
        if (exists) return;

        var policy = new DiscountPolicy
        {
            Code      = code,
            IsActive  = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        configure(policy);
        db.DiscountPolicies.Add(policy);
        await db.SaveChangesAsync(ct);
    }
}
