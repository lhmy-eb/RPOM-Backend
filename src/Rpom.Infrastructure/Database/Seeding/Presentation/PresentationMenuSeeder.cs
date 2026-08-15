using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Domain.Menu;

namespace Rpom.Infrastructure.Database.Seeding.Presentation;

/// <summary>Seeds the deterministic sellable catalog required by ATC and the presentation runbook.</summary>
public sealed class PresentationMenuSeeder(
    ApplicationDbContext db,
    IDateTimeProvider clock)
{
    private static readonly (string Code, string Name, string ParentCode, short Order)[] CategorySpecs =
    [
        ("KV_GOI", "Gỏi & Nộm", "HANG_BAN", 1),
        ("KV_CHIEN", "Món chiên", "HANG_BAN", 2),
        ("MC_COM", "Cơm", "HANG_BAN", 3),
        ("MC_PHO", "Phở & Bún", "HANG_BAN", 4),
        ("MC_MI", "Mì & Miến", "HANG_BAN", 5),
        ("LN_LAU", "Lẩu", "HANG_BAN", 6),
        ("DOUONG_NGOT", "Nước ngọt & Nước suối", "HANG_BAN", 7),
        ("TM_TRANGMIENG", "Tráng miệng", "HANG_BAN", 8),
        ("CB_SET", "Combo & Set Menu", "HANG_BAN", 9),
        ("NVL_THIT_GIA_CAM", "Thịt & gia cầm", "NGUYEN_VAT_LIEU", 1),
        ("NVL_HAI_SAN", "Hải sản", "NGUYEN_VAT_LIEU", 2),
        ("NVL_RAU_CU", "Rau, củ & nấm", "NGUYEN_VAT_LIEU", 3),
        ("NVL_TINH_BOT", "Gạo, bún, phở & mì", "NGUYEN_VAT_LIEU", 4),
        ("NVL_GIA_VI", "Gia vị & nước sốt", "NGUYEN_VAT_LIEU", 5),
        ("NVL_NUOC_DUNG", "Nước dùng & nguyên liệu chế biến", "NGUYEN_VAT_LIEU", 6),
        ("NVL_TRANG_MIENG", "Nguyên liệu tráng miệng", "NGUYEN_VAT_LIEU", 7),
        ("NVL_KHO_DEMO", "Vật tư kho trình diễn", "NGUYEN_VAT_LIEU", 8)
    ];

    public async Task SeedAsync(CancellationToken ct = default)
    {
        DateTime now = clock.UtcNow;
        await SeedCategoriesAsync(now, ct);
        await SeedSellableItemsAsync(now, ct);
        await SeedAreaMenusAsync(now, ct);
        await SynchronizeItemIdentityAsync(ct);
    }

    public Task SynchronizeItemIdentityAsync(CancellationToken ct = default)
    {
        return db.Database.ExecuteSqlRawAsync(
            "SELECT setval(pg_get_serial_sequence('public.items', 'id'), " +
            "GREATEST((SELECT COALESCE(MAX(id), 1) FROM public.items), 1), true)", ct);
    }

    private async Task SeedCategoriesAsync(DateTime now, CancellationToken ct)
    {
        Category hangBan = await GetOrCreateCategoryAsync(
            "HANG_BAN", "Hàng bán", null, 0, 1, now, ct);
        Category materials = await GetOrCreateCategoryAsync(
            "NGUYEN_VAT_LIEU", "Nguyên vật liệu", null, 0, 2, now, ct);

        var parents = new Dictionary<string, Category>
        {
            [hangBan.Code] = hangBan,
            [materials.Code] = materials
        };

        foreach (var spec in CategorySpecs)
        {
            Category parent = parents[spec.ParentCode];
            await GetOrCreateCategoryAsync(
                spec.Code,
                spec.Name,
                parent,
                (short)(parent.Level + 1),
                spec.Order,
                now,
                ct);
        }
    }

    private async Task<Category> GetOrCreateCategoryAsync(
        string code,
        string name,
        Category? parent,
        short level,
        short displayOrder,
        DateTime now,
        CancellationToken ct)
    {
        Category? row = await db.Categories.SingleOrDefaultAsync(x => x.Code == code, ct);
        if (row is null)
        {
            row = new Category
            {
                Code = code,
                Name = name,
                ParentId = parent?.Id,
                Level = level,
                DisplayOrder = displayOrder,
                Path = string.Empty,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Categories.Add(row);
            await db.SaveChangesAsync(ct);
            row.Path = $"{parent?.Path}{row.Id};";
            await db.SaveChangesAsync(ct);
            return row;
        }

        string expectedPath = $"{parent?.Path}{row.Id};";
        PresentationSeedGuard.Equal(row.Name, name, nameof(Category), code, nameof(row.Name));
        PresentationSeedGuard.Equal(row.ParentId, parent?.Id, nameof(Category), code, nameof(row.ParentId));
        PresentationSeedGuard.Equal(row.Level, level, nameof(Category), code, nameof(row.Level));
        PresentationSeedGuard.Equal(row.DisplayOrder, displayOrder, nameof(Category), code, nameof(row.DisplayOrder));
        PresentationSeedGuard.Equal(row.Path, expectedPath, nameof(Category), code, nameof(row.Path));
        PresentationSeedGuard.Equal(row.IsActive, true, nameof(Category), code, nameof(row.IsActive));
        return row;
    }

    private async Task SeedSellableItemsAsync(DateTime now, CancellationToken ct)
    {
        Dictionary<string, Uom> uoms = await db.Uoms.ToDictionaryAsync(x => x.Code, ct);
        Dictionary<string, Category> categories = await db.Categories.ToDictionaryAsync(x => x.Code, ct);
        Dictionary<string, int> stationIds = await db.KitchenStations
            .ToDictionaryAsync(x => x.Code, x => x.Id, ct);

        foreach (PresentationSeedCatalog.SellableItemSpec spec in PresentationSeedCatalog.SellableItems)
        {
            Item? byCode = await db.Items.SingleOrDefaultAsync(x => x.Code == spec.Code, ct);
            Item? byId = await db.Items.SingleOrDefaultAsync(x => x.Id == spec.Id, ct);
            int? stationId = spec.StationCode is null ? null : stationIds[spec.StationCode];
            int uomId = uoms[spec.UomCode].Id;
            int categoryId = categories[spec.CategoryCode].Id;

            if (byCode is null)
            {
                if (byId is not null)
                {
                    throw PresentationSeedGuard.Conflict(
                        $"Item ID {spec.Id} is occupied by '{byId.Code}', expected '{spec.Code}'.");
                }

                var item = new Item
                {
                    Id = spec.Id,
                    Code = spec.Code,
                    Name = spec.Name,
                    BaseUomId = uomId,
                    VatPercent = spec.VatPercent,
                    IsStockable = spec.IsStockable,
                    HasRecipe = spec.HasRecipe,
                    PrepMinutes = spec.PrepMinutes,
                    KitchenStationId = stationId,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                item.ItemCategories.Add(new ItemCategory
                {
                    CategoryId = categoryId,
                    IsMain = true,
                    CreatedAt = now
                });
                db.Items.Add(item);
                await db.SaveChangesAsync(ct);
                continue;
            }

            VerifyExistingItem(byCode, spec, uomId, stationId);
            if (byId is null || byId.Code != spec.Code)
            {
                throw PresentationSeedGuard.Conflict(
                    $"Item '{spec.Code}' has ID {byCode.Id}, expected fixed ID {spec.Id}.");
            }

            List<ItemCategory> links = await db.ItemCategories
                .Where(x => x.ItemId == byCode.Id).ToListAsync(ct);
            if (links.Count != 1 || !links[0].IsMain || links[0].CategoryId != categoryId)
            {
                throw PresentationSeedGuard.Conflict(
                    $"Item '{spec.Code}' must have exactly one main category '{spec.CategoryCode}'.");
            }
        }
    }

    private static void VerifyExistingItem(
        Item row,
        PresentationSeedCatalog.SellableItemSpec spec,
        int uomId,
        int? stationId)
    {
        PresentationSeedGuard.Equal(row.Id, spec.Id, nameof(Item), spec.Code, nameof(row.Id));
        PresentationSeedGuard.Equal(row.Name, spec.Name, nameof(Item), spec.Code, nameof(row.Name));
        PresentationSeedGuard.Equal(row.BaseUomId, uomId, nameof(Item), spec.Code, nameof(row.BaseUomId));
        PresentationSeedGuard.Equal(row.VatPercent, spec.VatPercent, nameof(Item), spec.Code, nameof(row.VatPercent));
        PresentationSeedGuard.Equal(row.IsStockable, spec.IsStockable, nameof(Item), spec.Code, nameof(row.IsStockable));
        PresentationSeedGuard.Equal(row.HasRecipe, spec.HasRecipe, nameof(Item), spec.Code, nameof(row.HasRecipe));
        PresentationSeedGuard.Equal(row.PrepMinutes, spec.PrepMinutes, nameof(Item), spec.Code, nameof(row.PrepMinutes));
        PresentationSeedGuard.Equal(row.KitchenStationId, stationId, nameof(Item), spec.Code, nameof(row.KitchenStationId));
        PresentationSeedGuard.Equal(row.IsActive, true, nameof(Item), spec.Code, nameof(row.IsActive));
    }

    private async Task SeedAreaMenusAsync(DateTime now, CancellationToken ct)
    {
        int rootId = await db.Categories.Where(x => x.Code == "HANG_BAN")
            .Select(x => x.Id).SingleAsync(ct);

        // Only the four baseline areas get the menu root. Areas created later by the restaurant owner
        // choose their own categories through ERP and must not be rewritten by a rerun.
        HashSet<string> counterNames = PresentationSeedCatalog.Counters.Select(x => x.Name).ToHashSet();
        HashSet<string> areaNames = PresentationSeedCatalog.Counters
            .SelectMany(x => x.Areas).Select(x => x.Name).ToHashSet();
        List<int> areaIds = await db.Areas
            .Where(x => counterNames.Contains(x.Counter.Name) && areaNames.Contains(x.Name))
            .Select(x => x.Id)
            .ToListAsync(ct);

        foreach (int areaId in areaIds)
        {
            bool exists = await db.AreaMenuCategories
                .AnyAsync(x => x.AreaId == areaId && x.CategoryId == rootId, ct);
            if (!exists)
            {
                db.AreaMenuCategories.Add(new AreaMenuCategory
                {
                    AreaId = areaId,
                    CategoryId = rootId,
                    CreatedAt = now
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
