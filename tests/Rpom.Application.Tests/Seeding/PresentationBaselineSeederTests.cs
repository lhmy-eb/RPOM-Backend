using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Domain.Menu;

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
}
