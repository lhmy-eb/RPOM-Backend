using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Billing.DocumentProjection;
using Rpom.Application.Reports;
using Rpom.Application.Reports.IngredientConsumption;
using Rpom.Application.Reports.ItemReport;
using Rpom.Application.Reports.RevenueReport;
using Rpom.Domain.Inventory;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Seeding;

public sealed class PresentationReportHistorySeederTests : IAsyncLifetime
{
    private readonly SeedTestHost _host = new();

    public Task InitializeAsync() => _host.StartAsync(
        withDemo: false,
        withPresentationBaseline: true,
        withPresentationReportHistory: true);

    Task IAsyncLifetime.DisposeAsync() => _host.DisposeAsync().AsTask();

    [Fact]
    public async Task SeedAsync_CreatesDeterministicJulyHistoryOnlyFromOperationalItems()
    {
        DateTime from = new(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime to = new(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);

        var invoices = await _host.Db.TicketInvoices
            .Where(x => x.ClosedAt >= from && x.ClosedAt < to)
            .ToListAsync();

        invoices.Should().HaveCount(62);
        invoices.Select(x => x.ClosedAt.Date).Distinct().Should().HaveCount(31);
        invoices.Should().OnlyContain(x => x.TicketCode.StartsWith("RPT-202607-"));

        var invoiceTableCounts = await _host.Db.TicketInvoices
            .Where(x => x.ClosedAt >= from && x.ClosedAt < to)
            .Select(invoice => new
            {
                Total = invoice.Tables.Count,
                Primary = invoice.Tables.Count(table => table.IsPrimary)
            })
            .ToListAsync();
        invoiceTableCounts.Should().OnlyContain(x => x.Total >= 1 && x.Primary == 1);

        int[] atcIds = [5, 10, 12, 42, 60, 62, 76, 89, 91];
        (await _host.Db.TicketInvoiceLines
                .Where(x => x.TicketInvoice.ClosedAt >= from && x.TicketInvoice.ClosedAt < to)
                .AnyAsync(x => atcIds.Contains(x.ItemId)))
            .Should().BeFalse();
    }

    [Fact]
    public async Task SeedAsync_CreatesDocumentSafeInvoiceSnapshots()
    {
        List<TicketInvoice> invoices = await _host.Db.TicketInvoices
            .AsNoTracking()
            .Include(x => x.Lines)
            .Where(x => x.TicketCode.StartsWith("RPT-202607-"))
            .ToListAsync();

        invoices.Should().HaveCount(62);
        foreach (TicketInvoice invoice in invoices)
        {
            var result = BillingDocumentProjector.Project(
                BillingDocumentSourceFactory.FromInvoice(invoice, invoice.Lines.ToList()));

            result.IsSuccess.Should().BeTrue($"presentation invoice {invoice.TicketCode} must be document-safe");
        }
    }

    [Fact]
    public async Task SeedAsync_DoesNotCreateKitchenOrdersOrChangeCurrentStock()
    {
        (await _host.Db.Orders.CountAsync()).Should().Be(0);
        (await _host.Db.OrderItems.CountAsync()).Should().Be(0);

        var julyDeducts = await _host.Db.StockMovements
            .Where(x => x.MovementType == StockMovementType.Deduct
                        && x.CreatedAt >= new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc)
                        && x.CreatedAt < new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc))
            .ToListAsync();
        julyDeducts.Should().NotBeEmpty();

        var latestBalances = await _host.Db.StockMovements
            .GroupBy(x => x.ItemId)
            .Select(g => new { ItemId = g.Key, Balance = g.OrderByDescending(x => x.Id).Select(x => x.BalanceAfter).First() })
            .ToDictionaryAsync(x => x.ItemId, x => x.Balance);
        var stocks = await _host.Db.ItemStocks.ToDictionaryAsync(x => x.ItemId, x => x.CurrentQty);

        stocks.Should().OnlyContain(x => latestBalances[x.Key] == x.Value);
    }

    [Fact]
    public async Task SeedAsync_RerunIsIdempotent()
    {
        var before = new
        {
            Tickets = await _host.Db.Tickets.CountAsync(),
            Invoices = await _host.Db.TicketInvoices.CountAsync(),
            Lines = await _host.Db.TicketInvoiceLines.CountAsync(),
            InvoiceTables = await _host.Db.TicketInvoiceTables.CountAsync(),
            Movements = await _host.Db.StockMovements.CountAsync()
        };

        await _host.SeedPresentationReportHistoryAgainAsync();
        _host.Db.ChangeTracker.Clear();

        var after = new
        {
            Tickets = await _host.Db.Tickets.CountAsync(),
            Invoices = await _host.Db.TicketInvoices.CountAsync(),
            Lines = await _host.Db.TicketInvoiceLines.CountAsync(),
            InvoiceTables = await _host.Db.TicketInvoiceTables.CountAsync(),
            Movements = await _host.Db.StockMovements.CountAsync()
        };
        after.Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task SeedAsync_PopulatesRevenueItemAndIngredientReportsForWholeJuly()
    {
        var filter = new ReportFilter(
            new DateTime(2026, 7, 1),
            new DateTime(2026, 7, 31),
            null, null, null, null);

        var revenue = await new RevenueReport.Handler(_host.Db)
            .Handle(new RevenueReport.Query(filter), default);
        revenue.IsSuccess.Should().BeTrue();
        revenue.Value.BillCount.Should().Be(62);
        revenue.Value.RevenueTrend.Should().HaveCount(31);
        revenue.Value.CashAmount.Should().BeGreaterThan(0m);
        revenue.Value.QrAmount.Should().BeGreaterThan(0m);

        var items = await new ItemReport.Handler(_host.Db)
            .Handle(new ItemReport.Query(filter), default);
        items.IsSuccess.Should().BeTrue();
        items.Value.Should().HaveCount(5);

        var ingredients = await new IngredientConsumption.Handler(_host.Db)
            .Handle(new IngredientConsumption.Query(filter), default);
        ingredients.IsSuccess.Should().BeTrue();
        ingredients.Value.Should().NotBeEmpty();
    }
}
