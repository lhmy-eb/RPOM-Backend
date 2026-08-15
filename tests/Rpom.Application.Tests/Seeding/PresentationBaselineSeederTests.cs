using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database.Seeding.Presentation;

namespace Rpom.Application.Tests.Seeding;

public sealed class PresentationBaselineSeederTests(PresentationBaselineSeedFixture fixture)
    : IClassFixture<PresentationBaselineSeedFixture>
{
    private readonly SeedTestHost _host = fixture;

    [Fact]
    public async Task SeedAsync_RerunIsIdempotent()
    {
        var before = new
        {
            Items = await _host.Db.Items.CountAsync(),
            Bom = await _host.Db.BomLines.CountAsync(),
            Movements = await _host.Db.StockMovements.CountAsync(),
            Entries = await _host.Db.PriceEntries.CountAsync(),
            Tables = await _host.Db.Tables.CountAsync()
        };

        await _host.SeedPresentationBaselineAgainAsync();
        _host.Db.ChangeTracker.Clear();

        var after = new
        {
            Items = await _host.Db.Items.CountAsync(),
            Bom = await _host.Db.BomLines.CountAsync(),
            Movements = await _host.Db.StockMovements.CountAsync(),
            Entries = await _host.Db.PriceEntries.CountAsync(),
            Tables = await _host.Db.Tables.CountAsync()
        };
        after.Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task SeedAsync_DoesNotCreateSalesOrPaymentTransactions()
    {
        (await _host.Db.Tickets.CountAsync()).Should().Be(0);
        (await _host.Db.Orders.CountAsync()).Should().Be(0);
        (await _host.Db.OrderItems.CountAsync()).Should().Be(0);
        (await _host.Db.CashDrawerSessions.CountAsync()).Should().Be(0);
        (await _host.Db.Payments.CountAsync()).Should().Be(0);
        (await _host.Db.PaymentTransactions.CountAsync()).Should().Be(0);
        (await _host.Db.TicketInvoices.CountAsync()).Should().Be(0);
        (await _host.Db.EInvoices.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SeedAsync_FailsFastWhenAnAtcIdIsOccupiedByAnotherItem()
    {
        await using var host = new SeedTestHost();
        await host.StartAsync(withDemo: false, withPresentationRestaurant: true);
        int uomId = await host.Db.Uoms.Where(x => x.Code == "phan").Select(x => x.Id).SingleAsync();
        host.Db.Items.Add(new Item
        {
            Id = 5,
            Code = "ITEM_XUNG_DOT",
            Name = "Món chiếm ID ATC",
            BaseUomId = uomId,
            VatPercent = 8m,
            PrepMinutes = 1,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await host.Db.SaveChangesAsync();

        Func<Task> act = host.SeedPresentationBaselineAgainAsync;
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Item ID 5*ITEM_XUNG_DOT*KV_GOI_005*");
    }

    [Fact]
    public async Task SeedAsync_ConcurrentFirstRunsSerializeWithoutDuplicateOpeningStock()
    {
        await using var host = new SeedTestHost();
        await host.StartAsync(withDemo: false);

        Func<Task> act = async () => await Task.WhenAll(
            host.SeedPresentationBaselineAgainAsync(),
            host.SeedPresentationBaselineAgainAsync());

        await act.Should().NotThrowAsync();
        host.Db.ChangeTracker.Clear();
        (await host.Db.StockMovements.CountAsync()).Should().Be(
            PresentationSeedCatalog.Materials.Count + PresentationSeedCatalog.DirectStockItems.Count);
    }

    [Fact]
    public async Task SeedAsync_RollsBackAllPresentationWritesWhenPostflightFails()
    {
        await using var host = new SeedTestHost();
        await host.StartAsync(withDemo: false);
        host.Db.DiscountPolicies.Add(new DiscountPolicy
        {
            Code = "AUTO_XUNG_DOT",
            Name = "Chính sách tự động ngoài baseline",
            DiscountType = DiscountType.TicketThreshold,
            IsAutoApply = true,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await host.Db.SaveChangesAsync();

        Func<Task> act = host.SeedPresentationBaselineAgainAsync;
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*automatic discount policies*");
        host.Db.ChangeTracker.Clear();

        (await host.Db.Counters.CountAsync()).Should().Be(0);
        (await host.Db.Items.CountAsync(x => x.Code == "KV_GOI_005")).Should().Be(0);
        (await host.Db.StockMovements.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SeedAsync_RejectsAnyNonAtcItemRoutedToBn()
    {
        await using var host = new SeedTestHost();
        await host.StartAsync(withDemo: false, withPresentationBaseline: true);
        int uomId = await host.Db.Uoms.Where(x => x.Code == "phan").Select(x => x.Id).SingleAsync();
        int stationId = await host.Db.KitchenStations.Where(x => x.Code == "BN")
            .Select(x => x.Id).SingleAsync();
        host.Db.Items.Add(new Item
        {
            Code = "MON_NGOAI_ATC",
            Name = "Món ngoài ATC",
            BaseUomId = uomId,
            VatPercent = 8m,
            PrepMinutes = 5,
            KitchenStationId = stationId,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        await host.Db.SaveChangesAsync();

        Func<Task> act = host.SeedPresentationBaselineAgainAsync;
        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*Non-ATC*station 'BN'*");
    }

    [Fact]
    public async Task SeedAsync_DoesNotAttachMenuToUnrelatedAreas()
    {
        await using var host = new SeedTestHost();
        await host.StartAsync(withDemo: false, withPresentationBaseline: true);
        var counter = new Counter
        {
            Name = "Quầy Không Thuộc Baseline",
            DisplayOrder = 99,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var area = new Area
        {
            Counter = counter,
            Name = "Khu Không Thuộc Baseline",
            DisplayOrder = 1,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        host.Db.Areas.Add(area);
        await host.Db.SaveChangesAsync();

        await host.SeedPresentationBaselineAgainAsync();
        host.Db.ChangeTracker.Clear();

        (await host.Db.AreaMenuCategories.AnyAsync(x => x.AreaId == area.Id)).Should().BeFalse();
    }
}
