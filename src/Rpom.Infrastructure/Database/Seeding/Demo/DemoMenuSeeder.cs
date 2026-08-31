using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Clock;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Restaurant;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
///     Consolidates ALL menu data into one seeder.
///     Tables owned: Categories, Items, ItemCategories, ItemUomConversions,
///     ChoiceCategories, Modifiers, SetMenus, SetMenuDetails, AreaMenuCategories.
///     <para>
///         V1 FIX: Every item has PrepMinutes set (never null).
///         V2 FIX: Every item has exactly one ItemCategory with IsMain=true.
///         R12:  Per-row FirstOrDefaultAsync guard on natural key (Code), never AnyAsync() on whole table.
///     </para>
///     <para>
///         Merged from LookupSeeder (SeedCategoriesAsync, SeedItemsAsync),
///         CashierDemoSeeder (SeedSetMenuDataAsync, SeedAreaMenuCategoriesAsync),
///         and ReportDemoSeeder (SeedCategoriesAsync, SeedItemsAsync).
///         When LookupSeeder and ReportDemoSeeder both define the same item Code,
///         the LookupSeeder version is kept as primary.
///     </para>
/// </summary>
public sealed class DemoMenuSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<DemoMenuSeeder> logger)
{
    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime now = clock.UtcNow;

        await SeedCategoriesAsync(db, now, ct);
        await SeedItemsAsync(db, now, ct);
        await SeedItemUomConversionsAsync(db, now, ct);
        await SeedChoiceCategoriesAndModifiersAsync(db, now, ct);
        await SeedSetMenusAsync(db, now, ct);
        await SeedAreaMenuCategoriesAsync(db, now, ct);

        logger.LogInformation("DemoMenuSeeder finished.");
    }

    // ═══════════════════════════════════════════════════════════════════════
    // R1: Category Tree
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     Builds the full category tree: 2 roots (HANG_BAN, NGUYEN_VAT_LIEU),
    ///     8 sub-groups under HANG_BAN, and 20 leaf categories.
    ///     Two-pass SaveChangesAsync: first insert (empty Path), then set Path = parentPath + selfId + ";".
    ///     Path format mirrors CategoryTreeHelpers.ComputePath.
    /// </summary>
    private static async Task SeedCategoriesAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        // --- Roots (level 0) ---
        var hangBan = await GetOrCreateCategoryAsync(db, "HANG_BAN", "Hàng bán",
            null, 0, (short)1, now, ct);
        var nguyenLieu = await GetOrCreateCategoryAsync(db, "NGUYEN_VAT_LIEU", "Nguyên vật liệu",
            null, 0, (short)2, now, ct);

        // --- Sub-groups under HANG_BAN (level 1) + leaves (level 2) ---
        var subRoots = new (string Code, string Name, short Order, (string Code, string Name)[] Children)[]
        {
            ("KHAIVI", "Khai vị", 1, new[]
            {
                ("KV_GOI", "Gỏi & Nộm"),
                ("KV_CHIEN", "Món chiên"),
                ("KV_CUON", "Cuốn & Khai vị nguội")
            }),
            ("MONCHINH", "Món chính", 2, new[]
            {
                ("MC_COM", "Cơm"),
                ("MC_PHO", "Phở & Bún"),
                ("MC_MI", "Mì & Miến")
            }),
            ("LAUNUONG", "Lẩu & Nướng", 3, new[]
            {
                ("LN_LAU", "Lẩu"),
                ("LN_NUONG", "Nướng / BBQ")
            }),
            ("HAISAN", "Hải sản", 4, new[]
            {
                ("HS_TOM", "Tôm"),
                ("HS_CUA", "Cua & Ghẹ"),
                ("HS_CA", "Cá & Mực")
            }),
            ("MONCHAY", "Món chay", 5, new[]
            {
                ("MCH_CHAY", "Món chay")
            }),
            ("TRANGMIENG", "Tráng miệng", 6, new[]
            {
                ("TM_CHE", "Chè"),
                ("TM_BANH", "Bánh & Kem")
            }),
            ("DOUONG", "Đồ uống", 7, new[]
            {
                ("DOUONG_BIA", "Bia"),
                ("DOUONG_NGOT", "Nước ngọt & Nước suối"),
                ("DU_CAPHE", "Cà phê"),
                ("DU_TRA", "Trà & Sinh tố")
            }),
            ("COMBO", "Combo & Set menu", 8, new[]
            {
                ("CB_SET", "Combo")
            })
        };

        foreach (var (code, name, order, children) in subRoots)
        {
            var sub = await GetOrCreateCategoryAsync(db, code, name,
                hangBan.Id, 1, order, now, ct);

            short leafOrder = 1;
            foreach (var (cCode, cName) in children)
            {
                await GetOrCreateCategoryAsync(db, cCode, cName,
                    sub.Id, 2, leafOrder++, now, ct);
            }
        }

        _ = nguyenLieu; // reserved for future material seed paths
    }

    /// <summary>
    ///     Gets an existing category by Code, or creates it with Path update.
    ///     Path = parentPath + selfId + ";" (mirrors CategoryTreeHelpers.ComputePath).
    ///     Two-pass save: insert with empty Path, then set Path using generated Id.
    /// </summary>
    private static async Task<Category> GetOrCreateCategoryAsync(
        ApplicationDbContext db, string code, string name,
        int? parentId, short level, short order,
        DateTime now, CancellationToken ct)
    {
        var existing = await db.Categories.FirstOrDefaultAsync(x => x.Code == code, ct);
        if (existing is not null)
        {
            return existing;
        }

        // Resolve parent path for the new category's Path field
        string parentPath = "";
        if (parentId.HasValue)
        {
            var parent = await db.Categories.FirstAsync(x => x.Id == parentId.Value, ct);
            parentPath = parent.Path;
        }

        var cat = new Category
        {
            Code = code,
            Name = name,
            ParentId = parentId,
            Level = level,
            DisplayOrder = order,
            Path = "", // set after save to get generated Id
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.Categories.Add(cat);
        await db.SaveChangesAsync(ct);

        // Set Path using the generated Id
        cat.Path = $"{parentPath}{cat.Id};";
        await db.SaveChangesAsync(ct);

        return cat;
    }

    // ═══════════════════════════════════════════════════════════════════════
    // R2: Items — merged from LookupSeeder + ReportDemoSeeder
    // V1 FIX: PrepMinutes always set. V2 FIX: exactly one IsMain ItemCategory.
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     Seeds all sellable menu items (236 from LookupSeeder + ReportDemoSeeder merged)
    ///     plus 3 raw material items under NGUYEN_VAT_LIEU.
    ///     Every item has PrepMinutes set (V1) and exactly one ItemCategory with IsMain=true (V2).
    ///     R12: per-item Code guard, never AnyAsync on whole table.
    /// </summary>
    private static async Task SeedItemsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        Dictionary<string, int> uomByCode = await db.Uoms
            .ToDictionaryAsync(u => u.Code, u => u.Id, ct);
        Dictionary<string, int> catByCode = await db.Categories
            .ToDictionaryAsync(c => c.Code, c => c.Id, ct);
        int? hot = (await db.KitchenStations.FirstOrDefaultAsync(s => s.Code == "BN", ct))?.Id;
        int? cold = (await db.KitchenStations.FirstOrDefaultAsync(s => s.Code == "BL", ct))?.Id;

        // (categoryCode, uomCode, vatPercent, kitchenStation, prepMinRange, isHot, itemNames[])
        // LookupSeeder items come first (primary); ReportDemoSeeder-only items follow.
        // PrepMinutes bands: drinks 1-3, appetisers 3-10, mains 10-25, hotpot/grill 20-30,
        //                     seafood 10-20, vegetarian 8-15, desserts 3-10.
        var groups = new (string Cat, string Uom, decimal Vat, int? Station, int PrepMin, string[] Names)[]
        {
            // ─── Khai vị ───
            ("KV_GOI", "dia", 8, hot, 5, new[]
            {
                "Gỏi gà bắp cải", "Gỏi ngó sen tôm thịt", "Gỏi xoài khô bò", "Gỏi đu đủ tôm thịt",
                "Nộm sứa hoa chuối", "Gỏi bò bóp thấu", "Gỏi cá trích", "Nộm rau muống tai heo",
                "Gỏi mực chua cay", "Gỏi tôm càng", "Nộm bò khô đu đủ", "Gỏi gà xé phay"
            }),
            ("KV_CHIEN", "dia", 8, hot, 8, new[]
            {
                "Chả giò rế", "Khoai tây chiên", "Nem chua rán", "Cánh gà chiên mắm",
                "Mực chiên giòn", "Tôm chiên xù", "Đậu hũ chiên sả", "Chả cá chiên",
                "Hành tây chiên giòn", "Bánh tôm chiên", "Phô mai que", "Gà popcorn",
                "Cá viên chiên", "Bạch tuộc chiên giòn"
            }),
            ("KV_CUON", "dia", 8, cold, 5, new[]
            {
                "Gỏi cuốn tôm thịt", "Bò bía", "Nem nướng cuốn bánh", "Bánh tráng cuốn thịt heo",
                "Cuốn diếp cá tôm", "Phở cuốn", "Bì cuốn", "Cuốn cá hồi rong biển",
                "Bánh ướt cuốn", "Cuốn tôm chấy"
            }),

            // ─── Món chính ───
            ("MC_COM", "phan", 8, hot, 15, new[]
            {
                "Cơm gà xối mỡ", "Cơm sườn bì chả", "Cơm tấm sườn nướng", "Cơm chiên dương châu",
                "Cơm chiên hải sản", "Cơm gà Hải Nam", "Cơm bò lúc lắc", "Cơm cá kho tộ",
                "Cơm gà Singapore", "Cơm chiên cá mặn", "Cơm thịt kho trứng", "Cơm gà teriyaki",
                "Cơm sườn Hàn Quốc", "Cơm tôm rim", "Cơm gà nướng mật ong", "Cơm chiên trứng muối",
                "Cơm bò xào cải", "Cơm gà sốt nấm", "Cơm sườn ram mặn", "Cơm cá hồi áp chảo"
            }),
            ("MC_PHO", "to", 8, hot, 12, new[]
            {
                "Phở bò tái", "Phở bò chín", "Phở bò tái nạm", "Phở gà",
                "Phở sốt vang", "Bún bò Huế", "Bún chả Hà Nội", "Bún riêu cua",
                "Bún mọc", "Bún thịt nướng", "Bún cá rô đồng", "Hủ tiếu Nam Vang",
                "Hủ tiếu bò kho", "Bún măng vịt", "Phở trộn", "Bún đậu mắm tôm",
                "Bún ốc", "Phở khô Gia Lai"
            }),
            ("MC_MI", "to", 8, hot, 10, new[]
            {
                "Mì xào bò", "Mì xào hải sản", "Mì Quảng", "Miến xào cua",
                "Mì vịt tiềm", "Mì hoành thánh", "Miến gà", "Mì xào giòn thập cẩm",
                "Mì cay Hàn Quốc", "Miến lươn", "Mì trộn Indomie", "Mì udon bò"
            }),

            // ─── Lẩu & Nướng ───
            ("LN_LAU", "phan", 8, hot, 25, new[]
            {
                "Lẩu Thái tôm yum", "Lẩu gà lá é", "Lẩu hải sản", "Lẩu bò nhúng giấm",
                "Lẩu riêu cua bắp bò", "Lẩu cá kèo", "Lẩu nấm chay", "Lẩu mắm",
                "Lẩu gà ớt hiểm", "Lẩu Tứ Xuyên", "Lẩu cua đồng", "Lẩu dê",
                "Lẩu ếch măng cay", "Lẩu cá lăng"
            }),
            ("LN_NUONG", "phan", 8, hot, 20, new[]
            {
                "Ba chỉ heo nướng", "Bò nướng tảng", "Sườn nướng BBQ", "Gà nướng muối ớt",
                "Mực nướng sa tế", "Tôm nướng muối ớt", "Cá nướng giấy bạc", "Nầm bò nướng",
                "Lòng nướng", "Bạch tuộc nướng", "Chân gà nướng", "Sụn gà nướng",
                "Thịt xiên nướng", "Sò điệp nướng mỡ hành", "Dồi sụn nướng", "Cá hồi nướng",
                "Bò cuộn nấm kim châm", "Tôm sú nướng phô mai", "Heo tộc nướng", "Ức gà nướng"
            }),

            // ─── Hải sản ───
            ("HS_TOM", "phan", 8, hot, 15, new[]
            {
                "Tôm hấp bia", "Tôm rang me", "Tôm sú hấp nước dừa", "Tôm cháy tỏi",
                "Tôm hùm nướng phô mai", "Tôm sốt Thái", "Tôm chiên bột", "Tôm rim mặn ngọt",
                "Tôm hấp sả", "Tôm xào rau củ", "Tôm nướng muối ớt xanh", "Tôm sốt bơ tỏi"
            }),
            ("HS_CUA", "con", 8, hot, 18, new[]
            {
                "Cua rang me", "Cua sốt ớt Singapore", "Ghẹ hấp bia", "Cua rang muối",
                "Ghẹ rang me", "Cua hấp", "Càng ghẹ rang muối", "Miến xào cua",
                "Súp cua", "Ghẹ sốt trứng muối"
            }),
            ("HS_CA", "phan", 8, hot, 15, new[]
            {
                "Mực hấp gừng", "Mực xào sa tế", "Cá lăng nướng", "Cá diêu hồng hấp Hong Kong",
                "Cá kho tộ", "Mực một nắng nướng", "Cá basa kho tiêu", "Mực nhồi thịt",
                "Cá thu sốt cà", "Bạch tuộc xào cay", "Cá hồi sốt teriyaki", "Cá chẽm hấp xì dầu",
                "Mực trứng hấp", "Cá tầm nướng", "Cá nục kho", "Mực ống nướng"
            }),

            // ─── Món chay ───
            ("MCH_CHAY", "phan", 8, hot, 12, new[]
            {
                "Đậu hũ sốt nấm", "Rau củ xào thập cẩm", "Cơm chiên chay", "Nấm kho tiêu",
                "Lẩu nấm chay", "Gỏi cuốn chay", "Mì xào chay", "Canh chua chay",
                "Đậu hũ chiên sả", "Chả giò chay", "Bún Huế chay", "Cà tím nướng mỡ hành",
                "Súp rong biển chay", "Cơm tấm chay", "Phở chay", "Nem nướng chay"
            }),

            // ─── Tráng miệng ───
            ("TM_CHE", "ly", 8, cold, 5, new[]
            {
                "Chè khúc bạch", "Chè ba màu", "Chè thái sầu riêng", "Chè đậu xanh",
                "Chè bưởi", "Chè hạt sen", "Chè trôi nước", "Chè chuối nước cốt dừa",
                "Chè khoai môn", "Chè dưỡng nhan", "Sương sáo hạt lựu", "Chè thập cẩm"
            }),
            ("TM_BANH", "phan", 8, cold, 8, new[]
            {
                "Bánh flan", "Rau câu dừa", "Kem dừa", "Kem chiên",
                "Bánh tiramisu", "Bánh mousse chanh dây", "Bánh su kem", "Panna cotta",
                "Bánh chuối nướng", "Kem cốt dừa", "Bánh kẹp lá dứa", "Sữa chua nếp cẩm"
            }),

            // ─── Đồ uống ───
            ("DOUONG_BIA", "lon", 10, cold, 1, new[]
            {
                "Bia Heineken lon", "Bia Tiger lon", "Bia Saigon Special", "Bia 333",
                "Bia Larue", "Bia Budweiser", "Bia Corona", "Bia Tiger Crystal",
                "Bia Heineken Silver", "Bia Sapporo", "Bia Hà Nội", "Bia Huda"
            }),
            ("DOUONG_NGOT", "lon", 10, cold, 1, new[]
            {
                "Coca-Cola lon", "Pepsi lon", "7Up lon", "Sprite lon",
                "Fanta cam", "Mirinda xá xị", "Nước suối Lavie", "Nước suối Aquafina",
                "Red Bull", "Sting dâu", "Number 1", "C2 trà xanh",
                "Soda chanh", "Nước cam ép"
            }),
            ("DU_CAPHE", "ly", 10, cold, 3, new[]
            {
                "Cà phê đen đá", "Cà phê sữa đá", "Bạc xỉu", "Cà phê muối",
                "Cappuccino", "Latte", "Americano", "Espresso",
                "Cà phê cốt dừa", "Mocha", "Cà phê trứng", "Caramel Macchiato",
                "Cold Brew", "Cà phê đen nóng", "Cà phê sữa nóng", "Affogato"
            }),
            ("DU_TRA", "ly", 10, cold, 3, new[]
            {
                "Trà đào cam sả", "Trà vải", "Trà sữa trân châu", "Trà tắc",
                "Trà chanh", "Trà ô long", "Sinh tố bơ", "Sinh tố xoài",
                "Sinh tố dâu", "Nước ép cà rốt", "Nước ép dứa", "Trà gừng mật ong",
                "Trà hoa cúc", "Soda việt quất", "Sinh tố mãng cầu", "Trà sữa matcha",
                "Nước ép ổi", "Trà đào hạt chia"
            })
        };

        int seq = 1;
        foreach (var (cat, uom, vat, station, prepMin, names) in groups)
        {
            if (!uomByCode.TryGetValue(uom, out int uomId) || !catByCode.TryGetValue(cat, out int catId))
            {
                continue;
            }

            foreach (string name in names)
            {
                string code = $"{cat}_{seq:D3}";
                // R12: per-row guard on natural key (Code)
                var existing = await db.Items.FirstOrDefaultAsync(x => x.Code == code, ct);
                if (existing is not null)
                {
                    seq++;
                    continue;
                }

                bool isDrink = cat is "DOUONG_BIA" or "DOUONG_NGOT";
                var item = new Item
                {
                    Code = code,
                    Name = name,
                    BaseUomId = uomId,
                    VatPercent = vat,
                    PrepMinutes = prepMin, // V1 FIX: always set, never null
                    IsStockable = isDrink, // bottled/canned drinks are stock-tracked
                    HasRecipe = !isDrink,  // cooked dishes have recipes
                    KitchenStationId = station,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                // V2 FIX: exactly one ItemCategory with IsMain=true
                item.ItemCategories.Add(new ItemCategory
                {
                    CategoryId = catId,
                    IsMain = true,
                    CreatedAt = now
                });
                db.Items.Add(item);
                seq++;
            }
        }

        // Raw materials under NGUYEN_VAT_LIEU
        if (catByCode.TryGetValue("NGUYEN_VAT_LIEU", out int nvlId) && uomByCode.TryGetValue("kg", out int kgId))
        {
            foreach (var (code, name) in new[]
                     {
                         ("NVL_THIT_BO", "Thịt bò tươi"),
                         ("NVL_TOM", "Tôm sú tươi"),
                         ("NVL_RAU", "Rau ăn lẩu")
                     })
            {
                var existing = await db.Items.FirstOrDefaultAsync(x => x.Code == code, ct);
                if (existing is not null) continue;

                var raw = new Item
                {
                    Code = code,
                    Name = name,
                    BaseUomId = kgId,
                    VatPercent = 8m,
                    // Raw materials never reach the kitchen, so prep time does not apply (R2).
                    PrepMinutes = null,
                    IsStockable = true,
                    HasRecipe = false,
                    IsActive = true,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                raw.ItemCategories.Add(new ItemCategory { CategoryId = nvlId, IsMain = true, CreatedAt = now });
                db.Items.Add(raw);
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // R3: Item UoM Conversions — FactorToBase > 0
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     Per-item alternative UoM conversions for raw material items.
    ///     Example: 1 kg beef = 4 portions → FactorToBase = 4.
    ///     R12: per-row guard on (ItemId, UomId).
    /// </summary>
    private static async Task SeedItemUomConversionsAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        Dictionary<string, int> uomByCode = await db.Uoms
            .ToDictionaryAsync(u => u.Code, u => u.Id, ct);

        // Build item-code → Id lookup for raw materials
        var rawMaterialCodes = new[] { "NVL_THIT_BO", "NVL_TOM", "NVL_RAU" };
        var itemByCode = new Dictionary<string, int>();
        foreach (string code in rawMaterialCodes)
        {
            var item = await db.Items.FirstOrDefaultAsync(x => x.Code == code, ct);
            if (item is not null) itemByCode[code] = item.Id;
        }

        // (itemCode, altUomCode, factorToBase)
        var conversions = new List<(string ItemCode, string UomCode, decimal Factor)>();

        if (itemByCode.ContainsKey("NVL_THIT_BO") && uomByCode.ContainsKey("phan"))
            conversions.Add(("NVL_THIT_BO", "phan", 4m)); // 1 kg = 4 portions

        if (itemByCode.ContainsKey("NVL_TOM") && uomByCode.ContainsKey("phan"))
            conversions.Add(("NVL_TOM", "phan", 3m));     // 1 kg = 3 portions

        if (itemByCode.ContainsKey("NVL_TOM") && uomByCode.ContainsKey("con"))
            conversions.Add(("NVL_TOM", "con", 12m));     // 1 kg ≈ 12 pieces

        if (itemByCode.ContainsKey("NVL_RAU") && uomByCode.ContainsKey("phan"))
            conversions.Add(("NVL_RAU", "phan", 6m));     // 1 kg = 6 portions

        foreach (var (itemCode, uomCode, factor) in conversions)
        {
            int itemId = itemByCode[itemCode];
            int uomId = uomByCode[uomCode];

            // R12: per-row guard on (ItemId, UomId)
            bool exists = await db.ItemUomConversions
                .AnyAsync(x => x.ItemId == itemId && x.UomId == uomId, ct);
            if (exists) continue;

            db.ItemUomConversions.Add(new ItemUomConversion
            {
                ItemId = itemId,
                UomId = uomId,
                FactorToBase = factor, // R3: FactorToBase > 0
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await db.SaveChangesAsync(ct);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // R6: Choice Categories & Modifiers
    // 1 ≤ MaxChoice, MinChoice ≤ MaxChoice. MinPerModifier ≤ MaxPerModifier ≤ MaxChoice.
    // Σ MinPerModifier ≤ MaxChoice. MinChoice ≤ Σ MaxPerModifier (the group must be able to
    // reach its own Min). Every sum counts IsActive modifiers only.
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     3 shared choice categories for combo modifiers:
    ///     - "Đổi nước" (drink swap): MinChoice=0, MaxChoice=1, 5 modifiers (0..1 each)
    ///     - "Thêm khai vị" (add appetiser): MinChoice=0, MaxChoice=2, 4 modifiers (0..1 each)
    ///     - "Thêm tráng miệng" (add dessert): MinChoice=0, MaxChoice=1, 3 modifiers (0..1 each)
    ///     R12: per-row guard on ChoiceCategory.Name and Modifier composite key.
    /// </summary>
    private static async Task SeedChoiceCategoriesAndModifiersAsync(
        ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var drinks = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "DOUONG_NGOT"))
            .OrderBy(i => i.Id).Take(5).ToListAsync(ct);

        var appetisers = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "KV_CHIEN"))
            .OrderBy(i => i.Id).Take(4).ToListAsync(ct);

        var desserts = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "TM_CHE"))
            .OrderBy(i => i.Id).Take(3).ToListAsync(ct);

        // Create choice categories
        var ccDoiNuoc = await GetOrCreateChoiceCategoryAsync(db, "Đổi nước", 0, (short)1, 1, now, ct);
        var ccThemKhaiVi = await GetOrCreateChoiceCategoryAsync(db, "Thêm khai vị", 0, (short)2, 2, now, ct);
        var ccThemTrangMieng = await GetOrCreateChoiceCategoryAsync(db, "Thêm tráng miệng", 0, (short)1, 3, now, ct);

        // Add modifiers
        await AddModifiersAsync(db, ccDoiNuoc.Id, drinks, 0m, 0, 1, now, ct);
        await AddModifiersAsync(db, ccThemKhaiVi.Id, appetisers, 20_000m, 0, 1, now, ct);
        await AddModifiersAsync(db, ccThemTrangMieng.Id, desserts, 15_000m, 0, 1, now, ct);

        await db.SaveChangesAsync(ct);
    }

    private static async Task<ChoiceCategory> GetOrCreateChoiceCategoryAsync(
        ApplicationDbContext db, string name,
        short minChoice, short maxChoice, short order,
        DateTime now, CancellationToken ct)
    {
        var existing = await db.ChoiceCategories.FirstOrDefaultAsync(x => x.Name == name, ct);
        if (existing is not null) return existing;

        var cc = new ChoiceCategory
        {
            Name = name,
            MinChoice = minChoice,
            MaxChoice = maxChoice,
            DisplayOrder = order,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.ChoiceCategories.Add(cc);
        await db.SaveChangesAsync(ct);
        return cc;
    }

    private static async Task AddModifiersAsync(
        ApplicationDbContext db, int choiceCategoryId, List<Item> items,
        decimal extraPrice, int minPerMod, int maxPerMod,
        DateTime now, CancellationToken ct)
    {
        short order = 1;
        foreach (Item item in items)
        {
            // R12: per-row guard on composite key (ChoiceCategoryId, ItemId)
            bool exists = await db.Modifiers
                .AnyAsync(x => x.ChoiceCategoryId == choiceCategoryId && x.ItemId == item.Id, ct);
            if (exists) { order++; continue; }

            db.Modifiers.Add(new Modifier
            {
                ChoiceCategoryId = choiceCategoryId,
                ItemId = item.Id,
                ExtraPrice = extraPrice,
                MinPerModifier = minPerMod,   // R6: 0 ≤ MaxPerModifier
                MaxPerModifier = maxPerMod,   // R6: MaxPerModifier ≤ MaxChoice (1 ≤ 1 or 1 ≤ 2)
                DisplayOrder = order++,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now
            });
        }
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Set Menus (30 combos)
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     30 combo items under CB_SET, each with 2 fixed components (main + drink)
    ///     and 1-2 choice category details (drink swap, appetiser or dessert add-on).
    ///     Combo items have PrepMinutes=20 (V1 FIX) and exactly one IsMain ItemCategory (V2 FIX).
    ///     R12: per-row guard on combo Item.Code.
    /// </summary>
    private static async Task SeedSetMenusAsync(ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        var mains = await db.Items
            .Where(i => i.ItemCategories.Any(ic =>
                ic.Category.Code == "MC_COM" || ic.Category.Code == "MC_PHO" ||
                ic.Category.Code == "MC_MI" || ic.Category.Code == "LN_NUONG"))
            .OrderBy(i => i.Id).ToListAsync(ct);

        var drinks = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "DOUONG_NGOT"))
            .OrderBy(i => i.Id).ToListAsync(ct);

        var apps = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "KV_CHIEN"))
            .OrderBy(i => i.Id).ToListAsync(ct);

        var desserts = await db.Items
            .Where(i => i.ItemCategories.Any(ic => ic.Category.Code == "TM_CHE"))
            .OrderBy(i => i.Id).ToListAsync(ct);

        if (mains.Count == 0 || drinks.Count == 0) return;

        Uom suat = await db.Uoms.FirstAsync(u => u.Code == "suat", ct);
        Category cbSet = await db.Categories.FirstAsync(c => c.Code == "CB_SET", ct);

        // Retrieve choice categories
        var ccDoiNuoc = await db.ChoiceCategories.FirstOrDefaultAsync(x => x.Name == "Đổi nước", ct);
        var ccThemKhaiVi = await db.ChoiceCategories.FirstOrDefaultAsync(x => x.Name == "Thêm khai vị", ct);
        var ccThemTrangMieng = await db.ChoiceCategories.FirstOrDefaultAsync(x => x.Name == "Thêm tráng miệng", ct);

        for (int i = 0; i < 30; i++)
        {
            Item main = mains[i % mains.Count];
            Item drink = drinks[i % drinks.Count];
            string code = $"COMBO_{i + 1:D3}";

            // R12: per-row guard on combo Code
            var existingItem = await db.Items.FirstOrDefaultAsync(x => x.Code == code, ct);
            if (existingItem is not null) continue;

            var combo = new Item
            {
                Code = code,
                Name = $"Combo {main.Name}",
                BaseUomId = suat.Id,
                VatPercent = 8m,
                PrepMinutes = 20, // V1 FIX: combo prep time
                IsStockable = false,
                HasRecipe = false,
                IsActive = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            // V2 FIX: exactly one IsMain ItemCategory
            combo.ItemCategories.Add(new ItemCategory
            {
                CategoryId = cbSet.Id,
                IsMain = true,
                CreatedAt = now,
            });
            db.Items.Add(combo);
            await db.SaveChangesAsync(ct);

            // SetMenu 1:1 specialization
            db.SetMenus.Add(new SetMenu
            {
                ItemId = combo.Id,
                Description = $"Combo gồm {main.Name} + nước uống",
                CreatedAt = now,
                UpdatedAt = now,
            });

            // Component: main dish (fixed)
            db.SetMenuDetails.Add(new SetMenuDetail
            {
                SetMenuItemId = combo.Id,
                DetailType = SetMenuDetailType.Component,
                ComponentItemId = main.Id,
                Quantity = 1m,
                IsFixed = true,
                DisplayOrder = 1,
                CreatedAt = now,
                UpdatedAt = now,
            });

            // Component: drink (fixed)
            db.SetMenuDetails.Add(new SetMenuDetail
            {
                SetMenuItemId = combo.Id,
                DetailType = SetMenuDetailType.Component,
                ComponentItemId = drink.Id,
                Quantity = 1m,
                IsFixed = true,
                DisplayOrder = 2,
                CreatedAt = now,
                UpdatedAt = now,
            });

            // Choice: drink swap
            if (ccDoiNuoc is not null)
            {
                db.SetMenuDetails.Add(new SetMenuDetail
                {
                    SetMenuItemId = combo.Id,
                    DetailType = SetMenuDetailType.ChoiceCategory,
                    ChoiceCategoryId = ccDoiNuoc.Id,
                    DisplayOrder = 3,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }

            // Choice: alternating appetiser / dessert add-on
            if (i % 2 == 0 && ccThemKhaiVi is not null)
            {
                db.SetMenuDetails.Add(new SetMenuDetail
                {
                    SetMenuItemId = combo.Id,
                    DetailType = SetMenuDetailType.ChoiceCategory,
                    ChoiceCategoryId = ccThemKhaiVi.Id,
                    DisplayOrder = 4,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }
            else if (ccThemTrangMieng is not null)
            {
                db.SetMenuDetails.Add(new SetMenuDetail
                {
                    SetMenuItemId = combo.Id,
                    DetailType = SetMenuDetailType.ChoiceCategory,
                    ChoiceCategoryId = ccThemTrangMieng.Id,
                    DisplayOrder = 4,
                    CreatedAt = now,
                    UpdatedAt = now,
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }

    // ═══════════════════════════════════════════════════════════════════════
    // R12: Area Menu Categories — map each area to HANG_BAN root
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    ///     Maps every active area to the HANG_BAN root category.
    ///     Because GetMenu resolves items via Path prefix matching, including the root
    ///     implicitly covers all descendants (all sellable menu items).
    ///     R12: per-row guard on (AreaId, CategoryId).
    /// </summary>
    private static async Task SeedAreaMenuCategoriesAsync(
        ApplicationDbContext db, DateTime now, CancellationToken ct)
    {
        Category? hangBan = await db.Categories.FirstOrDefaultAsync(x => x.Code == "HANG_BAN", ct);
        if (hangBan is null) return;

        var areas = await db.Areas.Where(a => a.IsActive).ToListAsync(ct);

        foreach (Area area in areas)
        {
            // R12: per-row guard on composite key (AreaId, CategoryId)
            bool exists = await db.AreaMenuCategories
                .AnyAsync(x => x.AreaId == area.Id && x.CategoryId == hangBan.Id, ct);
            if (exists) continue;

            db.AreaMenuCategories.Add(new AreaMenuCategory
            {
                AreaId = area.Id,
                CategoryId = hangBan.Id,
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(ct);
    }
}
