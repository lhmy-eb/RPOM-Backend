using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Domain.Menu;
using Rpom.Infrastructure.Database.Seeding.Presentation;

namespace Rpom.Application.Tests.Seeding;

public sealed class PresentationSeedRulesTests(PresentationInventorySeedFixture fixture)
    : IClassFixture<PresentationInventorySeedFixture>
{
    private readonly SeedTestHost _host = fixture;

    [Fact]
    public async Task RestaurantTopology_MatchesApprovedHierarchy()
    {
        var counters = await _host.Db.Counters
            .Include(x => x.Areas)
            .ThenInclude(x => x.Tables)
            .OrderBy(x => x.DisplayOrder)
            .ToListAsync();

        counters.Select(x => x.Name).Should().Equal("Quầy Trung Tâm", "Quầy Sân Vườn");
        counters.Should().OnlyContain(x => x.Areas.Count == 2);
        counters.SelectMany(x => x.Areas).SelectMany(x => x.Tables).Should().HaveCount(23);

        var central = counters.Single(x => x.Name == "Quầy Trung Tâm");
        central.Areas.Single(x => x.Name == "Sảnh chính").Tables.Select(x => x.Code)
            .Should().Contain(["T01", "T04", "T05", "T08", "T09", "T10"]);
        central.Areas.Single(x => x.Name == "Khu VIP").Tables.Select(x => x.Code)
            .Should().Contain(["VIP1", "VIP3", "VIP4"]);
    }

    [Fact]
    public async Task OperationalLookups_ContainExactRequiredRows()
    {
        (await _host.Db.KitchenStations.Select(x => x.Code).ToListAsync())
            .Should().BeEquivalentTo("BN", "BL");
        (await _host.Db.CancellationReasons.Where(x => x.IsActive).Select(x => x.Code).ToListAsync())
            .Should().Contain(["QUALITY", "MERGE"]);
        (await _host.Db.PosTerminals.Select(x => x.DeviceToken).ToListAsync())
            .Should().BeEquivalentTo(
                "rpom-pos-thu-ngan-01-2026",
                "rpom-pos-thu-ngan-02-2026");
    }

    [Fact]
    public async Task Areas_HaveApprovedServiceCharges()
    {
        var rows = await _host.Db.Areas.Select(x => new
        {
            x.Name,
            x.ServiceChargePercent,
            x.ServiceChargeVatPercent
        }).ToListAsync();

        rows.Should().ContainEquivalentOf(new
        {
            Name = "Khu VIP",
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 8m
        });
        rows.Should().ContainEquivalentOf(new
        {
            Name = "Phòng Riêng",
            ServiceChargePercent = 10m,
            ServiceChargeVatPercent = 8m
        });
    }

    [Fact]
    public async Task Menu_PersistsUnifiedHotKitchenAndColdDrinkRouting()
    {
        string[] hotCodes = PresentationSeedCatalog.SellableItems
            .Where(x => x.StationCode == "BN")
            .Select(x => x.Code)
            .ToArray();
        var hotItems = await _host.Db.Items
            .Where(x => hotCodes.Contains(x.Code))
            .Select(x => new { x.Code, Station = x.KitchenStation!.Code })
            .ToListAsync();

        hotItems.Should().HaveCount(hotCodes.Length)
            .And.OnlyContain(x => x.Station == "BN");

        string[] drinkCodes =
        [
            "DOUONG_NGOT_131", "DOUONG_NGOT_132", "DOUONG_NGOT_133",
            "DOUONG_NGOT_134", "DOUONG_NGOT_135", "DOUONG_NGOT_141",
            "DOUONG_NGOT_142"
        ];
        (await _host.Db.Items.Where(x => drinkCodes.Contains(x.Code))
                .Select(x => x.KitchenStation!.Code).ToListAsync())
            .Should().HaveCount(drinkCodes.Length).And.OnlyContain(x => x == "BL");

        (await _host.Db.Items.Where(x => x.Code == "CB_TRUA_VAN_PHONG")
                .Select(x => x.KitchenStationId).SingleAsync())
            .Should().BeNull();
    }

    [Fact]
    public async Task Menu_HasExactCatalogAndFourAreaMappings()
    {
        HashSet<string> expectedCodes = PresentationSeedCatalog.SellableItems
            .Select(x => x.Code).ToHashSet();
        var actualCodes = await _host.Db.Items.Where(x => expectedCodes.Contains(x.Code))
            .Select(x => x.Code).ToListAsync();

        actualCodes.Should().BeEquivalentTo(expectedCodes);
        (await _host.Db.AreaMenuCategories.CountAsync()).Should().Be(4);

        int containerId = await _host.Db.Items.Where(x => x.Code == "CB_TRUA_VAN_PHONG")
            .Select(x => x.Id).SingleAsync();
        (await _host.Db.SetMenus.AnyAsync(x => x.ItemId == containerId)).Should().BeFalse();
        (await _host.Db.ChoiceCategories.AnyAsync(x => x.Name == "Chọn nước dùng kèm"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Menu_EveryItemHasExactlyOneMainCategoryAndValidPath()
    {
        var itemIds = await _host.Db.Items.Select(x => x.Id).ToListAsync();
        var mainCounts = await _host.Db.ItemCategories.GroupBy(x => x.ItemId)
            .Select(x => new { ItemId = x.Key, MainCount = x.Count(y => y.IsMain) })
            .ToListAsync();
        mainCounts.Select(x => x.ItemId).Should().BeEquivalentTo(itemIds);
        mainCounts.Should().OnlyContain(x => x.MainCount == 1);

        var categories = await _host.Db.Categories
            .Select(x => new { x.Id, x.ParentId, x.Path, x.Level })
            .ToListAsync();
        var byId = categories.ToDictionary(x => x.Id);
        foreach (var category in categories)
        {
            category.Path.Should().EndWith($"{category.Id};");
            if (category.ParentId is int parentId)
            {
                category.Path.Should().Be($"{byId[parentId].Path}{category.Id};");
            }
        }
    }

    [Fact]
    public async Task Menu_NextErpCreatedItemReceivesAnIdAboveSeededRange()
    {
        int uomId = await _host.Db.Uoms.Where(x => x.Code == "phan").Select(x => x.Id).SingleAsync();
        int categoryId = await _host.Db.Categories.Where(x => x.Code == "MC_COM")
            .Select(x => x.Id).SingleAsync();
        var probe = new Item
        {
            Code = "SEQUENCE_PROBE",
            Name = "Món kiểm tra sequence",
            BaseUomId = uomId,
            VatPercent = 8m,
            PrepMinutes = 1,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        probe.ItemCategories.Add(new ItemCategory
        {
            CategoryId = categoryId,
            IsMain = true,
            CreatedAt = DateTime.UtcNow
        });

        _host.Db.Items.Add(probe);
        await _host.Db.SaveChangesAsync();

        probe.Id.Should().BeGreaterThan(143);

        _host.Db.Items.Remove(probe);
        await _host.Db.SaveChangesAsync();
    }

    [Fact]
    public async Task Pricing_HasOneDefaultVariantAndEverySellableItemPriced()
    {
        var table = await _host.Db.PriceTables.Include(x => x.PriceVariants)
            .SingleAsync(x => x.Code == "PT-NIEM-YET");
        table.PriceVariants.Select(x => x.Code).Should().Equal("PV-NIEM-YET");

        int variantId = table.PriceVariants.Single().Id;
        (await _host.Db.PriceEntries.CountAsync(x => x.PriceVariantId == variantId))
            .Should().Be(57);

        var salePrices = await _host.Db.PriceEntries
            .Include(x => x.Item)
            .Where(x => x.PriceVariantId == variantId
                        && (x.Item.Code == "MC_PHO_057" || x.Item.Code == "KV_CHIEN_013"))
            .ToDictionaryAsync(x => x.Item.Code, x => x.Price);
        (salePrices["MC_PHO_057"] * 3m + salePrices["KV_CHIEN_013"])
            .Should().Be(306_000m);
    }

    [Fact]
    public async Task Discounts_HaveOnlyTheApprovedAutomaticPolicies()
    {
        var policies = await _host.Db.DiscountPolicies
            .Include(x => x.Conditions)
            .OrderBy(x => x.Code)
            .ToListAsync();

        policies.Select(x => (x.Code, x.IsAutoApply)).Should().Equal(
            ("GIAM10", true),
            ("GIAM100", true));
        policies.Single(x => x.Code == "GIAM10").Conditions
            .Select(x => (x.ThresholdAmount, x.ApplyType, x.DiscountValue))
            .Should().BeEquivalentTo(
                [(200_000m, "PERCENT", 10m), (500_000m, "PERCENT", 15m)]);
        (await _host.Db.DiscountPolicies.AnyAsync(x => x.Code == "UUDAI_VIP5"))
            .Should().BeFalse();
        (await _host.Db.PriceVariants.AnyAsync(x => x.Code == "PV-VIP-UUDAI"))
            .Should().BeFalse();
    }

    [Fact]
    public async Task Inventory_EveryRecipeItemHasACompleteActiveBom()
    {
        string[] recipeCodes = PresentationSeedCatalog.SellableItems
            .Where(x => x.HasRecipe).Select(x => x.Code).ToArray();
        var rows = await _host.Db.Items
            .Where(x => recipeCodes.Contains(x.Code))
            .Select(x => new
            {
                x.Code,
                x.HasRecipe,
                ActiveLines = _host.Db.BomLines.Count(y => y.SellableItemId == x.Id && y.IsActive)
            })
            .ToListAsync();

        rows.Should().HaveCount(recipeCodes.Length);
        rows.Should().OnlyContain(x => x.HasRecipe && x.ActiveLines > 0);
        (await _host.Db.BomLines.CountAsync(x => x.IsActive))
            .Should().Be(PresentationSeedCatalog.BomLines.Count);
    }

    [Fact]
    public async Task Inventory_MaterialsAreStockableAndNeverRoutedToKitchen()
    {
        string[] materialCodes = PresentationSeedCatalog.Materials.Select(x => x.Code).ToArray();
        var materials = await _host.Db.Items.Where(x => materialCodes.Contains(x.Code))
            .Select(x => new { x.Code, x.IsStockable, x.HasRecipe, x.KitchenStationId })
            .ToListAsync();

        materials.Should().HaveCount(materialCodes.Length);
        materials.Should().OnlyContain(x => x.IsStockable && !x.HasRecipe && x.KitchenStationId == null);
    }

    [Fact]
    public async Task Inventory_St25IsAnIsolatedTenKilogramConversionProbe()
    {
        var rice = await _host.Db.Items.SingleAsync(x => x.Code == "NVL_GAO_ST25");
        (await _host.Db.ItemStocks.SingleAsync(x => x.ItemId == rice.Id)).CurrentQty
            .Should().Be(10m);
        var conversion = await _host.Db.ItemUomConversions
            .Include(x => x.Uom)
            .SingleAsync(x => x.ItemId == rice.Id);
        conversion.Uom.Code.Should().Be("g");
        conversion.FactorToBase.Should().Be(0.001m);
        (await _host.Db.BomLines.AnyAsync(x => x.MaterialItemId == rice.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task Inventory_DirectStockDrinksStartAtFortyEightUnits()
    {
        string[] codes = PresentationSeedCatalog.DirectStockItems.Select(x => x.ItemCode).ToArray();
        var balances = await _host.Db.ItemStocks
            .Where(x => codes.Contains(x.Item.Code))
            .Select(x => new { x.Item.Code, x.CurrentQty })
            .ToListAsync();

        balances.Should().HaveCount(codes.Length);
        balances.Should().OnlyContain(x => x.CurrentQty == 48m);
    }

    [Fact]
    public async Task Inventory_RerunDoesNotDuplicateOpeningMovementsOrChangeBalances()
    {
        int movementCount = await _host.Db.StockMovements.CountAsync();
        Dictionary<int, decimal> balances = await _host.Db.ItemStocks
            .ToDictionaryAsync(x => x.ItemId, x => x.CurrentQty);

        await _host.SeedPresentationInventoryAgainAsync();
        _host.Db.ChangeTracker.Clear();

        (await _host.Db.StockMovements.CountAsync()).Should().Be(movementCount);
        (await _host.Db.ItemStocks.ToDictionaryAsync(x => x.ItemId, x => x.CurrentQty))
            .Should().BeEquivalentTo(balances);
    }
}
