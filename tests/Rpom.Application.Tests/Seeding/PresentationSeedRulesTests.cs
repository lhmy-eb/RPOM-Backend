using FluentAssertions;
using Microsoft.EntityFrameworkCore;

namespace Rpom.Application.Tests.Seeding;

public sealed class PresentationSeedRulesTests(PresentationRestaurantSeedFixture fixture)
    : IClassFixture<PresentationRestaurantSeedFixture>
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
}
