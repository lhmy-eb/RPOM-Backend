using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Domain.Menu;
using Rpom.Infrastructure.Database.Seeding.Presentation;

namespace Rpom.Application.Tests.Seeding;

public sealed class PresentationSeedRulesTests(PresentationMenuSeedFixture fixture)
    : IClassFixture<PresentationMenuSeedFixture>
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
            .Should().BeEquivalentTo("BN", "BN2", "BL");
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
    public async Task Menu_PreservesAtcAndOperationsRouting()
    {
        int[] atcIds = PresentationSeedCatalog.AtcItemIds.ToArray();
        var atc = await _host.Db.Items
            .Where(x => atcIds.Contains(x.Id))
            .Select(x => new { x.Id, Station = x.KitchenStation!.Code })
            .ToListAsync();

        atc.Should().HaveCount(9).And.OnlyContain(x => x.Station == "BN");

        var nonAtcAtBn = await _host.Db.Items
            .Where(x => x.KitchenStation != null
                        && x.KitchenStation.Code == "BN"
                        && !atcIds.Contains(x.Id))
            .Select(x => x.Code)
            .ToListAsync();
        nonAtcAtBn.Should().BeEmpty();

        string[] operationsCodes =
        [
            "KV_CHIEN_013", "KV_CHIEN_017", "MC_COM_037", "MC_PHO_057", "MC_PHO_063"
        ];
        (await _host.Db.Items.Where(x => operationsCodes.Contains(x.Code))
                .Select(x => x.KitchenStation!.Code).ToListAsync())
            .Should().OnlyContain(x => x == "BN2");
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
}
