using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Cashier.GetFloorPlan;
using Rpom.Application.Cashier.GetTicketDetails;
using Rpom.Application.Cashier.GetTicketsOnTable;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class TicketTableReadModelTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _context = null!;
    private readonly DateTime _now = new(2026, 8, 22, 12, 0, 0, DateTimeKind.Utc);
    private int _counterId, _tableA, _tableB, _tableC, _staffId;
    private long _restaurantTicketId;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_database.GetConnectionString(), options => options
                .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _context = new ApplicationDbContext(options);
        await _context.Database.MigrateAsync();
        await SeedRestaurantTicketAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Restaurant_FloorProjectsSharedTicketCanonicalLockRolesAndDeduplicatedStats()
    {
        var result = await Floor(TicketTableMode.Restaurant).Handle(
            new GetFloorPlan.Query(_counterId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Mode.Should().Be("RESTAURANT");
        result.Value.Stats.Should().Be(new GetFloorPlan.FloorStats(1, 6, 600_000m, 3));
        result.Value.Areas.Single().Stats.Should().Be(result.Value.Stats);
        var cards = result.Value.Areas.Single().Tables.OrderBy(x => x.TableId).ToList();
        cards.Should().HaveCount(3);
        cards.Should().OnlyContain(x => x.Status == "OCCUPIED");
        cards.Should().OnlyContain(x => x.LatestTicket!.TicketId == _restaurantTicketId);
        cards.Should().OnlyContain(x => x.PrimaryTableId == _tableA);
        cards.Single(x => x.TableId == _tableA).OwnershipRole.Should().Be("PRIMARY");
        cards.Where(x => x.TableId != _tableA).Should().OnlyContain(x => x.OwnershipRole == "SECONDARY");
        cards.Should().OnlyContain(x => x.LockedByStaffId == _staffId);
    }

    [Fact]
    public async Task Restaurant_SecondaryReturnsSharedTicketAndDetailsListEveryOwnedTable()
    {
        var onSecondary = await new GetTicketsOnTable.Handler(_context, Clock()).Handle(
            new GetTicketsOnTable.Query(_tableB), CancellationToken.None);
        onSecondary.IsSuccess.Should().BeTrue();
        onSecondary.Value.Tickets.Should().ContainSingle();
        onSecondary.Value.Tickets[0].TicketId.Should().Be(_restaurantTicketId);
        onSecondary.Value.Tickets[0].PrimaryTableId.Should().Be(_tableA);
        onSecondary.Value.Tickets[0].OwnershipRole.Should().Be("SECONDARY");

        var details = await new GetTicketDetails.Handler(_context, Clock(), Rounding()).Handle(
            new GetTicketDetails.Query(_restaurantTicketId), CancellationToken.None);
        details.IsSuccess.Should().BeTrue();
        details.Value.Info.TableId.Should().Be(_tableA);
        details.Value.Tables.Select(x => x.TableId).Should().Equal(_tableA, _tableB, _tableC);
        details.Value.Tables.Select(x => x.TableCode).Should().Equal("T10", "T01", "T02");
        details.Value.Tables.Single(x => x.IsPrimary).TableId.Should().Be(_tableA);
    }

    [Fact]
    public async Task QuickService_TwoTicketsOnOneTableCountsTicketsOnceAndPhysicalTableOnce()
    {
        _context.TicketTableAssignments.RemoveRange(
            await _context.TicketTableAssignments.Where(x => x.TicketId == _restaurantTicketId).ToListAsync());
        _context.Tickets.Remove(await _context.Tickets.FindAsync(_restaurantTicketId) ?? throw new InvalidOperationException());
        DateTime now = _now.AddMinutes(1);
        var source = await OperationalContextAsync();
        Ticket first = Ticket(_tableA, source, "TK-QS-1", 2, 100_000m, now);
        Ticket second = Ticket(_tableA, source, "TK-QS-2", 3, 200_000m, now.AddMinutes(1));
        _context.Tickets.AddRange(first, second);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.AddRange(
            Assignment(first.Id, _tableA, true, now),
            Assignment(second.Id, _tableA, true, now));
        await _context.SaveChangesAsync();

        var result = await Floor(TicketTableMode.QuickService).Handle(
            new GetFloorPlan.Query(_counterId), CancellationToken.None);

        result.Value.Mode.Should().Be("QUICK_SERVICE");
        result.Value.Stats.Should().Be(new GetFloorPlan.FloorStats(2, 5, 300_000m, 1));
        GetFloorPlan.TableDto card = result.Value.Areas.Single().Tables.Single(x => x.TableId == _tableA);
        card.OpenTicketCount.Should().Be(2);
        card.PrimaryTableId.Should().Be(_tableA);
        card.OwnershipRole.Should().Be("PRIMARY");
    }

    private GetFloorPlan.Handler Floor(TicketTableMode mode) =>
        new(_context, Clock(), Config(), Mode(mode));

    private async Task SeedRestaurantTicketAsync()
    {
        DateTime now = _now;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "read", PasswordHash = "x", FullName = "Read Staff", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "Main", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now };
        var a = Table(area, "T10", now);
        var b = Table(area, "T01", now);
        var c = Table(area, "T02", now);
        var shift = new Shift { Code = "S1", Name = "Shift", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _context.AddRange(role, staff, counter, area, a, b, c, shift);
        await _context.SaveChangesAsync();
        var drawer = new CashDrawerSession { CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id, Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();
        var source = (area.Id, counter.Id, drawer.Id, shift.Id, staff.Id);
        Ticket ticket = Ticket(a.Id, source, "TK-REST", 6, 600_000m, now);
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.AddRange(
            Assignment(ticket.Id, a.Id, true, now),
            Assignment(ticket.Id, b.Id, false, now),
            Assignment(ticket.Id, c.Id, false, now));
        _context.TableLocks.Add(new TableLock { TableId = a.Id, StaffAccountId = staff.Id, StaffName = staff.FullName, AcquiredAt = now, LastHeartbeatAt = now.AddMinutes(9) });
        await _context.SaveChangesAsync();
        _counterId = counter.Id; _tableA = a.Id; _tableB = b.Id; _tableC = c.Id;
        _staffId = staff.Id; _restaurantTicketId = ticket.Id;
    }

    private async Task<(int areaId, int counterId, long drawerId, int shiftId, int staffId)> OperationalContextAsync()
    {
        var drawer = await _context.CashDrawerSessions.AsNoTracking().SingleAsync();
        int areaId = await _context.Tables.Where(x => x.Id == _tableA).Select(x => x.AreaId).SingleAsync();
        return (areaId, _counterId, drawer.Id, drawer.ShiftId, _staffId);
    }

    private static Ticket Ticket(int tableId, (int areaId, int counterId, long drawerId, int shiftId, int staffId) source,
        string code, short guests, decimal total, DateTime now) => new()
    {
        Code = code, TableId = tableId, AreaId = source.areaId, CounterId = source.counterId,
        CashDrawerSessionId = source.drawerId, ShiftId = source.shiftId, WaiterStaffId = source.staffId,
        GuestCount = guests, Status = TicketStatus.Open, OpenedAt = now, Subtotal = total,
        TotalAmount = total, ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m,
        CreatedAt = now, UpdatedAt = now
    };

    private static TicketTableAssignment Assignment(long ticketId, int tableId, bool primary, DateTime now) =>
        new() { TicketId = ticketId, TableId = tableId, IsPrimary = primary, AssignedAt = now };

    private static Table Table(Area area, string code, DateTime now) => new()
    {
        Area = area, Code = code, SeatCount = 4, Status = TableStatus.Occupied,
        IsActive = true, CreatedAt = now, UpdatedAt = now
    };

    private IDateTimeProvider Clock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now.AddMinutes(10));
        return clock;
    }

    private static IConfigValueService Config()
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return config;
    }

    private static ITicketTableModeService Mode(TicketTableMode mode)
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);
        return service;
    }

    private static IRoundingConfig Rounding()
    {
        var rounding = Substitute.For<IRoundingConfig>();
        foreach ((string key, short digits) in RoundingKeys.Defaults)
        {
            rounding.GetDigits(key).Returns(digits);
        }
        return rounding;
    }
}
