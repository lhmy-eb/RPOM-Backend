using FluentAssertions;
using Rpom.Infrastructure.Database.Seeding.Presentation;

namespace Rpom.Application.Tests.Seeding;

public sealed class PresentationSeedContractTests
{
    [Fact]
    public void AtcItems_KeepExactIdsCodesNamesAndStation()
    {
        var rows = PresentationSeedCatalog.SellableItems
            .Where(x => PresentationSeedCatalog.AtcItemIds.Contains(x.Id))
            .OrderBy(x => x.Id)
            .Select(x => (x.Id, x.Code, x.Name, x.StationCode))
            .ToArray();

        rows.Should().Equal(
            (5, "KV_GOI_005", "Nộm sứa hoa chuối", "BN"),
            (10, "KV_GOI_010", "Gỏi tôm càng", "BN"),
            (12, "KV_GOI_012", "Gỏi gà xé phay", "BN"),
            (42, "MC_COM_042", "Cơm gà Hải Nam", "BN"),
            (60, "MC_PHO_060", "Phở gà", "BN"),
            (62, "MC_PHO_062", "Bún bò Huế", "BN"),
            (76, "MC_MI_076", "Mì xào hải sản", "BN"),
            (89, "LN_LAU_089", "Lẩu hải sản", "BN"),
            (91, "LN_LAU_091", "Lẩu riêu cua bắp bò", "BN"));
    }

    [Fact]
    public void Catalog_HasApprovedShape()
    {
        PresentationSeedCatalog.Counters.Should().HaveCount(2);
        PresentationSeedCatalog.Counters.Should().OnlyContain(x => x.Areas.Count == 2);
        PresentationSeedCatalog.Counters.SelectMany(x => x.Areas)
            .SelectMany(x => x.Tables).Should().HaveCount(23);
        PresentationSeedCatalog.SellableItems.Should().HaveCount(57);
        PresentationSeedCatalog.SellableItems.Count(x => x.Id is >= 101 and <= 140)
            .Should().Be(40);
    }

    [Fact]
    public void Catalog_UsesOneHotKitchenAndKeepsColdRouting()
    {
        PresentationSeedCatalog.Stations.Select(x => x.Code)
            .Should().Equal("BN", "BL");
        PresentationSeedCatalog.SellableItems
            .Should().NotContain(x => x.StationCode == "BN2");
        PresentationSeedCatalog.SellableItems
            .Where(x => x.CategoryCode == "DOUONG_NGOT")
            .Should().OnlyContain(x => x.StationCode == "BL");
        PresentationSeedCatalog.SellableItems.Single(x => x.Code == "CB_TRUA_VAN_PHONG")
            .StationCode.Should().BeNull();
    }

    [Fact]
    public void EveryRecipeHasSemanticBomAndEveryBomMaterialExists()
    {
        HashSet<string> materialCodes = PresentationSeedCatalog.Materials
            .Select(x => x.Code).ToHashSet();
        var recipes = PresentationSeedCatalog.SellableItems.Where(x => x.HasRecipe).ToList();

        recipes.Should().OnlyContain(x =>
            PresentationSeedCatalog.BomLines.Any(b => b.SellableItemCode == x.Code));
        PresentationSeedCatalog.BomLines.Should()
            .OnlyContain(x => materialCodes.Contains(x.MaterialCode));
        PresentationSeedCatalog.BomLines.Should().OnlyContain(x => x.Quantity > 0m);
    }

    [Fact]
    public void WarehouseDemoRice_IsNeverConsumedByARecipe()
    {
        PresentationSeedCatalog.Materials.Should().ContainSingle(x =>
            x.Code == "NVL_GAO_ST25"
            && x.BaseUomCode == "kg"
            && x.OpeningQuantity == 10m
            && x.LowStockThreshold == 2m);
        PresentationSeedCatalog.BomLines.Should()
            .NotContain(x => x.MaterialCode == "NVL_GAO_ST25");
    }

    [Fact]
    public void OpeningInventory_MatchesTheApprovedCategoryProfileAndTwentyPercentThreshold()
    {
        PresentationSeedCatalog.Materials
            .Where(x => x.CategoryCode == "NVL_THIT_GIA_CAM")
            .Should().OnlyContain(x => x.OpeningQuantity == 15m && x.LowStockThreshold == 3m);
        PresentationSeedCatalog.DirectStockItems.Should().OnlyContain(x =>
            x.OpeningQuantity == 48m && x.LowStockThreshold == 9.6m);
    }
}
