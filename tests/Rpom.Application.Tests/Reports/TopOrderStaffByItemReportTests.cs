using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Reports;
using Rpom.Application.Reports.ItemReport;
using Rpom.Application.Reports.TopOrderStaffByItemReport;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Reports;

public sealed class TopOrderStaffByItemReportTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private readonly DateTime _day = new(2026, 8, 20, 12, 0, 0, DateTimeKind.Utc);
    private Counter _counter = null!;
    private Area _area = null!;
    private Table _table = null!;
    private Shift _shift = null!;
    private CashDrawerSession _drawer = null!;
    private Uom _uom = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(), x => x.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention().Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        await SeedReferenceDataAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task ClosedTickets_AttributesSignedNetQuantityToOrderCreators()
    {
        var staff = await SeedStaffAsync((11, "alice", "Alice"), (12, "bob", "Bob"), (13, "cara", "Cara"), (14, "dave", "Dave"));
        var coffee = await SeedItemAsync("CF01", "Coffee");
        var tea = await SeedItemAsync("TE01", "Tea");

        await SeedLineAsync("closed-one", TicketStatus.Closed, _day, staff[11].Id, coffee, 5m);
        await SeedLineAsync("closed-two", TicketStatus.Closed, _day, staff[12].Id, coffee, 4m);
        await SeedLineAsync("closed-three", TicketStatus.Closed, _day, staff[13].Id, coffee, 1m);
        await SeedLineAsync("refund", TicketStatus.Closed, _day, staff[14].Id, coffee, -2m);
        await SeedLineAsync("cancelled-line", TicketStatus.Closed, _day, staff[14].Id, coffee, 99m, OrderItemStatus.Cancelled);
        await SeedLineAsync("open", TicketStatus.Open, null, staff[14].Id, coffee, 99m);
        await SeedLineAsync("cancelled-ticket", TicketStatus.Cancelled, null, staff[14].Id, coffee, 99m);
        await SeedLineAsync("outside", TicketStatus.Closed, _day.AddDays(-1), staff[14].Id, coffee, 99m);
        await SeedLineAsync("tea-a", TicketStatus.Closed, _day, staff[11].Id, tea, 2m);
        await SeedLineAsync("tea-b", TicketStatus.Closed, _day, staff[12].Id, tea, -2m);

        var handler = new TopOrderStaffByItemReport.Handler(_ctx);
        var result = await handler.Handle(new TopOrderStaffByItemReport.Query(Filter()), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        TopOrderStaffByItemReport.Response coffeeReport = result.Value.Single(x => x.ItemCode == "CF01");
        coffeeReport.TotalQuantity.Should().Be(8m);
        coffeeReport.TopStaff.Select(x => x.StaffAccountId).Should().Equal(11, 12, 13);
        coffeeReport.TopStaff.Select(x => x.Quantity).Should().Equal(5m, 4m, 1m);
        coffeeReport.TopStaff.Select(x => x.PercentageOfItemQuantity).Should().Equal(62.50m, 50.00m, 12.50m);
        coffeeReport.TopStaff.Should().NotContain(x => x.StaffAccountId == 14);
        result.Value.Single(x => x.ItemCode == "TE01").TopStaff.Should().OnlyContain(x => x.PercentageOfItemQuantity == 0m);
    }

    [Fact]
    public async Task AppliesDirectTicketFilters_SnapshotKeys_Search_AndDeterministicTies()
    {
        var staff = await SeedStaffAsync((11, "alice", "Alice"), (12, "bob", "Bob"), (13, "cara", "Cara"));
        var coffeeA = await SeedItemAsync("CF01", "Coffee Arabica");
        var coffeeB = await SeedItemAsync("CF02", "Coffee Blend");
        var otherCounter = await SeedCounterAreaTableAsync("Other");

        // Mép cửa sổ báo cáo là mép ngày VIỆT NAM, không phải 00:00/23:59:59 UTC — hai dòng này cố ý
        // nằm sát hai đầu để chứng minh cả hai đều được tính vào.
        DateOnly reportDate = DateOnly.FromDateTime(_day);
        await SeedLineAsync("from", TicketStatus.Closed,
            VietnamTime.StartOfDayUtc(reportDate), staff[11].Id, coffeeA, 2m);
        await SeedLineAsync("to", TicketStatus.Closed,
            VietnamTime.StartOfDayUtc(reportDate.AddDays(1)).AddTicks(-1), staff[12].Id, coffeeA, 2m);
        await SeedLineAsync("tie", TicketStatus.Closed, _day, staff[13].Id, coffeeA, 2m);
        await SeedLineAsync("bucket-b", TicketStatus.Closed, _day, staff[11].Id, coffeeB, 6m);
        await SeedLineAsync("other-counter", TicketStatus.Closed, _day, staff[11].Id, coffeeA, 50m, context: otherCounter);

        var handler = new TopOrderStaffByItemReport.Handler(_ctx);
        var counterResult = await handler.Handle(new TopOrderStaffByItemReport.Query(Filter(counterId: _counter.Id)), CancellationToken.None);
        var areaResult = await handler.Handle(new TopOrderStaffByItemReport.Query(Filter(areaId: _area.Id), coffeeA.Id), CancellationToken.None);
        var searchResult = await handler.Handle(new TopOrderStaffByItemReport.Query(Filter(), Search: "bLeNd"), CancellationToken.None);
        var emptyResult = await handler.Handle(new TopOrderStaffByItemReport.Query(Filter(), Search: "missing"), CancellationToken.None);

        counterResult.Value.Select(x => x.ItemCode).Should().Equal("CF01", "CF02");
        counterResult.Value.Single(x => x.ItemCode == "CF01").TopStaff.Select(x => x.StaffAccountId).Should().Equal(11, 12, 13);
        areaResult.Value.Should().ContainSingle().Which.TotalQuantity.Should().Be(6m);
        searchResult.Value.Should().ContainSingle().Which.ItemCode.Should().Be("CF02");
        emptyResult.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task ExcludesLegacyOrdersWithoutCreators()
    {
        var staff = await SeedStaffAsync((11, "alice", "Alice"));
        var coffee = await SeedItemAsync("CF01", "Coffee");
        await SeedLineAsync("valid", TicketStatus.Closed, _day, staff[11].Id, coffee, 2m);
        await SeedLineAsync("legacy", TicketStatus.Closed, _day, null, coffee, 7m);

        var result = await new TopOrderStaffByItemReport.Handler(_ctx)
            .Handle(new TopOrderStaffByItemReport.Query(Filter()), CancellationToken.None);

        result.Value.Should().ContainSingle().Which.TotalQuantity.Should().Be(2m);
    }

    [Fact]
    public async Task ReconcilesWithItemReport_WhenClosedTicketSnapshotsMatch()
    {
        var staff = await SeedStaffAsync((11, "alice", "Alice"), (12, "bob", "Bob"));
        var coffee = await SeedItemAsync("CF01", "Coffee");
        await SeedLineAsync("reconcile-positive", TicketStatus.Closed, _day, staff[11].Id, coffee, 5m);
        await SeedLineAsync("reconcile-refund", TicketStatus.Closed, _day, staff[12].Id, coffee, -2m);
        await SeedInvoiceAsync("reconcile-positive", coffee, 5m);
        await SeedInvoiceAsync("reconcile-refund", coffee, -2m);

        var topStaff = await new TopOrderStaffByItemReport.Handler(_ctx)
            .Handle(new TopOrderStaffByItemReport.Query(Filter()), CancellationToken.None);
        var itemReport = await new ItemReport.Handler(_ctx)
            .Handle(new ItemReport.Query(Filter()), CancellationToken.None);

        topStaff.Value.Single().TotalQuantity.Should().Be(itemReport.Value.Single().TotalQuantity);
    }

    [Fact]
    public async Task KeepsDifferentItemSnapshotsInSeparateBuckets()
    {
        var staff = await SeedStaffAsync((11, "alice", "Alice"));
        var coffee = await SeedItemAsync("CF01", "Coffee");
        await SeedLineAsync("current-snapshot", TicketStatus.Closed, _day, staff[11].Id, coffee, 2m);
        await SeedLineAsync("legacy-snapshot", TicketStatus.Closed, _day, staff[11].Id, coffee, 3m,
            itemCode: "CF00", itemName: "Coffee legacy");

        var result = await new TopOrderStaffByItemReport.Handler(_ctx)
            .Handle(new TopOrderStaffByItemReport.Query(Filter()), CancellationToken.None);

        result.Value.Select(x => new { x.ItemId, x.ItemCode, x.TotalQuantity }).Should().Equal(
            new { ItemId = coffee.Id, ItemCode = "CF00", TotalQuantity = 3m },
            new { ItemId = coffee.Id, ItemCode = "CF01", TotalQuantity = 2m });
    }

    [Fact]
    public async Task OrdersEqualQuantitySnapshotsByStableOrdinalItemFields()
    {
        var staff = await SeedStaffAsync((11, "alice", "Alice"));
        var coffee = await SeedItemAsync("CF01", "Coffee");
        await SeedLineAsync("later-code", TicketStatus.Closed, _day, staff[11].Id, coffee, 2m,
            itemCode: "CF02", itemName: "Coffee");
        await SeedLineAsync("earlier-code", TicketStatus.Closed, _day, staff[11].Id, coffee, 2m,
            itemCode: "CF01", itemName: "Coffee");

        var result = await new TopOrderStaffByItemReport.Handler(_ctx)
            .Handle(new TopOrderStaffByItemReport.Query(Filter()), CancellationToken.None);

        result.Value.Select(x => x.ItemCode).Should().Equal("CF01", "CF02");
    }

    private ReportFilter Filter(int? counterId = null, int? areaId = null) =>
        new(_day.Date, _day.Date, counterId, areaId, null, null);

    private async Task SeedReferenceDataAsync()
    {
        var role = new Role { Id = 1, Code = "TEST", Name = "Test", IsSystemRole = true, CreatedAt = _day, UpdatedAt = _day };
        _counter = new Counter { Id = 1, Name = "Main", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _area = new Area { Id = 1, CounterId = 1, Name = "Main area", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _table = new Table { Id = 1, AreaId = 1, Code = "T1", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _shift = new Shift { Id = 1, Code = "DAY", Name = "Day", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 0), IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _uom = new Uom { Id = 1, Code = "EA", Name = "Each", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var opener = new StaffAccount { Id = 1, Username = "opener", FullName = "Opener", PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _drawer = new CashDrawerSession { Id = 1, CounterId = 1, ShiftId = 1, OpenedByStaffAccountId = 1, OpenedAt = _day.AddHours(-1), OpeningCash = 0, Status = CashDrawerStatus.Open, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(role, _counter, _area, _table, _shift, _uom, opener, _drawer);
        await _ctx.SaveChangesAsync();
    }

    private async Task<Dictionary<int, StaffAccount>> SeedStaffAsync(params (int Id, string Username, string Name)[] values)
    {
        var staff = values.Select(x => new StaffAccount { Id = x.Id, Username = x.Username, FullName = x.Name, PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day }).ToArray();
        _ctx.StaffAccounts.AddRange(staff);
        await _ctx.SaveChangesAsync();
        return staff.ToDictionary(x => x.Id);
    }

    private async Task<Item> SeedItemAsync(string code, string name)
    {
        var item = new Item { Code = code, Name = name, BaseUomId = _uom.Id, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Items.Add(item);
        await _ctx.SaveChangesAsync();
        return item;
    }

    private async Task<(Counter Counter, Area Area, Table Table, CashDrawerSession Drawer)> SeedCounterAreaTableAsync(string prefix)
    {
        var counter = new Counter { Id = 2, Name = prefix, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();
        var area = new Area { Id = 2, CounterId = counter.Id, Name = prefix, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var table = new Table { Id = 2, AreaId = area.Id, Code = prefix, SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();
        _ctx.Tables.Add(table);
        var drawer = new CashDrawerSession { Id = 2, CounterId = counter.Id, ShiftId = _shift.Id, OpenedByStaffAccountId = 1, OpenedAt = _day.AddHours(-1), OpeningCash = 0, Status = CashDrawerStatus.Open, CreatedAt = _day, UpdatedAt = _day };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();
        return (counter, area, table, drawer);
    }

    private async Task SeedLineAsync(string code, string ticketStatus, DateTime? closedAt, int? staffId, Item item, decimal quantity, string itemStatus = OrderItemStatus.Done, (Counter Counter, Area Area, Table Table, CashDrawerSession Drawer)? context = null, string? itemCode = null, string? itemName = null)
    {
        var location = context ?? (_counter, _area, _table, _drawer);
        var ticket = new Ticket { Code = code, CounterId = location.Counter.Id, AreaId = location.Area.Id, TableId = location.Table.Id, CashDrawerSessionId = location.Drawer.Id, ShiftId = _shift.Id, Status = ticketStatus, GuestCount = 1, OpenedAt = _day.AddHours(-1), ClosedAt = closedAt, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();
        var order = new Order { TicketId = ticket.Id, OrderNumber = 1, Status = OrderStatus.Sent, SentAt = _day, CreatedByStaffId = staffId, CreatedAt = _day, UpdatedAt = _day };
        _ctx.Orders.Add(order);
        await _ctx.SaveChangesAsync();
        _ctx.OrderItems.Add(new OrderItem { OrderId = order.Id, TicketId = ticket.Id, ItemId = item.Id, ItemCode = itemCode ?? item.Code, ItemName = itemName ?? item.Name, UomId = _uom.Id, UomCode = _uom.Code, UomName = _uom.Name, Quantity = quantity, Status = itemStatus, SentAt = _day, CreatedAt = _day, UpdatedAt = _day });
        await _ctx.SaveChangesAsync();
    }

    private async Task SeedInvoiceAsync(string ticketCode, Item item, decimal quantity)
    {
        var ticket = await _ctx.Tickets.SingleAsync(x => x.Code == ticketCode);
        _ctx.TicketInvoices.Add(new TicketInvoice
        {
            TicketId = ticket.Id,
            TicketCode = ticket.Code,
            CounterId = ticket.CounterId,
            AreaId = ticket.AreaId,
            ShiftId = ticket.ShiftId,
            TableId = ticket.TableId,
            TableCode = _table.Code,
            GuestCount = ticket.GuestCount,
            Subtotal = quantity,
            TotalAmount = quantity,
            PaidAmount = quantity,
            OpenedAt = ticket.OpenedAt,
            ClosedAt = ticket.ClosedAt!.Value,
            CreatedAt = _day,
            Lines = [new TicketInvoiceLine
            {
                ItemId = item.Id, ItemCode = item.Code, ItemName = item.Name,
                UomCode = _uom.Code, UomName = _uom.Name, Quantity = quantity,
                LineSubtotal = quantity, TotalAmount = quantity, CreatedAt = _day
            }]
        });
        await _ctx.SaveChangesAsync();
    }
}
