using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Domain.Access;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class KitchenPrintEnqueueTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _stationId;
    private long _regularOiId;
    private int _detailId;
    private static readonly DateTime Now = new(2026, 6, 30, 10, 0, 0, DateTimeKind.Utc);

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        // Seed FK graph: KitchenStation, Items, Order, OrderItem, OrderItemDetail, PrintConfig.
        var station = new KitchenStation { Code = "BN", Name = "Bep Nong", IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        _ctx.KitchenStations.Add(station);
        await _ctx.SaveChangesAsync();
        _stationId = station.Id;

        // Item that routes to this station (regular item).
        var uom = new Uom { Code = "DIA", Name = "Dia", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var item1 = new Item { Code = "PHOBO", Name = "Pho bo", BaseUom = uom, KitchenStation = station,
            IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        // Set-menu container item (no KitchenStation).
        var itemSet = new Item { Code = "COMBO", Name = "Combo Bo Ne", BaseUom = uom,
            KitchenStationId = null, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.AddRange(uom, item1, itemSet);
        await _ctx.SaveChangesAsync();

        // Minimal FK graph for OrderItem: Counter -> Area -> Table -> Shift -> CashDrawerSession -> Ticket -> Order.
        var counter = new Counter { Name = "Q1", DisplayOrder = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var area = new Area { Counter = counter, Name = "A1", DisplayOrder = 1, IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = Now, UpdatedAt = Now };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available,
            IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var shift = new Shift { Code = "S", Name = "Sang", BeginTime = new TimeOnly(0, 0),
            EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var role = new Role { Code = "STAFF", Name = "Staff", IsSystemRole = true, CreatedAt = Now, UpdatedAt = Now };
        var staff = new StaffAccount { Role = role, Username = "test", PasswordHash = "x",
            FullName = "Test", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var drawer = new CashDrawerSession { Counter = counter, Shift = shift, OpenedByStaff = staff,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = Now, CreatedAt = Now, UpdatedAt = Now };
        _ctx.AddRange(counter, area, table, shift, role, staff, drawer);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket { Table = table, Area = area, Counter = counter,
            CashDrawerSession = drawer, Shift = shift, Code = "TK-001", GuestCount = 2,
            Status = TicketStatus.Open, OpenedAt = Now, CreatedAt = Now, UpdatedAt = Now };
        var order = new Order { Ticket = ticket, OrderNumber = 1, Status = OrderStatus.Sent,
            SentAt = Now, CreatedAt = Now, UpdatedAt = Now };
        _ctx.AddRange(ticket, order);
        await _ctx.SaveChangesAsync();

        // Regular OrderItem for item1 (KitchenStationId set).
        var regularOi = new OrderItem { Order = order, Ticket = ticket, Item = item1,
            ItemCode = "PHOBO", ItemName = "Pho bo", Uom = uom, UomCode = "DIA", UomName = "Dia",
            Quantity = 1, KitchenStationId = _stationId, Status = OrderItemStatus.Pending,
            SentAt = Now, CreatedAt = Now, UpdatedAt = Now };
        _ctx.OrderItems.Add(regularOi);
        await _ctx.SaveChangesAsync();
        _regularOiId = regularOi.Id;

        // Set-menu OrderItem (KitchenStationId = null).
        var setOi = new OrderItem { Order = order, Ticket = ticket, Item = itemSet,
            ItemCode = "COMBO", ItemName = "Combo Bo Ne", Uom = uom, UomCode = "DIA", UomName = "Dia",
            Quantity = 1, KitchenStationId = null, Status = OrderItemStatus.Pending,
            SentAt = Now, CreatedAt = Now, UpdatedAt = Now };
        var detail = new OrderItemDetail { OrderItem = setOi, Item = item1, ItemName = "Bo ne",
            ComponentType = ComponentType.MainComponent, Quantity = 1, CreatedAt = Now };
        _ctx.AddRange(setOi, detail);
        await _ctx.SaveChangesAsync();
        _detailId = detail.Id;

        // PrintConfig for BEP at the station.
        _ctx.PrintConfigs.Add(new PrintConfig { KitchenStationId = _stationId,
            PrintType = PrintType.Bep, PrinterName = "EPSON_BN", UpdatedAt = Now });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(Now);
        return c;
    }

    [Fact]
    public async Task Regular_item_enqueues_one_job_to_its_station()
    {
        var sut = new PrintJobEnqueuer(_ctx, Clock());
        await sut.EnqueueKitchenJobsAsync(new[] { _regularOiId }, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        var jobs = await _ctx.PrintJobs.ToListAsync();
        jobs.Should().HaveCount(1);
        jobs[0].PrintType.Should().Be(PrintType.Bep);
        jobs[0].EntityType.Should().Be(PrintEntityType.OrderItem);
        jobs[0].EntityId.Should().Be(_regularOiId);
        jobs[0].KitchenStationId.Should().Be(_stationId);
        jobs[0].PrinterName.Should().Be("EPSON_BN");
    }

    [Fact]
    public async Task SetMenu_container_enqueues_per_detail_with_station()
    {
        var sut = new PrintJobEnqueuer(_ctx, Clock());
        // Pass the set-menu order item id (KitchenStationId=null). The enqueuer should
        // find its detail (which has Item.KitchenStationId set) and create 1 job.
        var setOiId = await _ctx.OrderItems
            .Where(oi => oi.KitchenStationId == null)
            .Select(oi => oi.Id).FirstAsync();

        await sut.EnqueueKitchenJobsAsync(new[] { setOiId }, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        var jobs = await _ctx.PrintJobs.ToListAsync();
        jobs.Should().ContainSingle();
        jobs[0].EntityType.Should().Be(PrintEntityType.OrderItemDetail);
        jobs[0].EntityId.Should().Be(_detailId);
        jobs[0].KitchenStationId.Should().Be(_stationId);
    }
}
