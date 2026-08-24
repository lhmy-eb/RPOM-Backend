using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;
using PreviewT = Rpom.Application.Cashier.SplitTicketPreview.SplitTicketPreview;
using SplitT = Rpom.Application.Cashier.SplitTicket.SplitTicket;

namespace Rpom.Application.Tests.Cashier;

public sealed class RestaurantSplitTicketTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;
    private int _tableA;
    private int _tableB;
    private int _tableC;
    private long _sourceTicketId;
    private long _orderItemId;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _database.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;
        _context = new ApplicationDbContext(options);
        await _context.Database.MigrateAsync();
        _now = DateTime.UtcNow;
        await SeedSourceAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task SecondaryTable_BecomesDestinationPrimary_WithoutHoldCheck()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                Arg.Any<int>(), Arg.Any<long?>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Rpom.Domain.Reservation.ReservationErrors.TableHeld));

        var result = await Split(TicketTableMode.Restaurant, hold).Handle(
            Command(destinationTableId: _tableB, movedGuests: 2),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await AssertGuestsAsync(result.Value.DestinationTicketId, 2, 2);
        await AssertPrimaryAsync(_sourceTicketId, _tableA);
        await AssertPrimaryAsync(result.Value.DestinationTicketId, _tableB);
        (await _context.TicketTableAssignments.AnyAsync(x =>
            x.TicketId == _sourceTicketId && x.TableId == _tableB)).Should().BeFalse();
        await hold.DidNotReceiveWithAnyArgs().EnsureOwnershipIncreaseAllowedAsync(default, default, default);
    }

    [Fact]
    public async Task EmptySameAreaTable_BecomesDestinationPrimary_SourceKeepsSecondary()
    {
        IReservationHoldGuard hold = TicketTableTestDoubles.AllowHold();

        var result = await Split(TicketTableMode.Restaurant, hold).Handle(
            Command(destinationTableId: _tableC, movedGuests: 2),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await AssertGuestsAsync(result.Value.DestinationTicketId, 2, 2);
        await AssertPrimaryAsync(result.Value.DestinationTicketId, _tableC);
        (await _context.TicketTableAssignments.AnyAsync(x =>
            x.TicketId == _sourceTicketId && x.TableId == _tableB && !x.IsPrimary)).Should().BeTrue();
        await hold.Received(1).EnsureOwnershipIncreaseAllowedAsync(
            _tableC, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task EmptyCrossAreaTable_RejectsWithoutMutation()
    {
        Counter counter = await _context.Counters.SingleAsync();
        var otherArea = new Area
        {
            CounterId = counter.Id, Name = "Khu B", IsActive = true,
            ServiceChargePercent = 10m, ServiceChargeVatPercent = 8m,
            CreatedAt = _now, UpdatedAt = _now
        };
        var otherTable = NewTable(otherArea, "B01");
        _context.AddRange(otherArea, otherTable);
        await _context.SaveChangesAsync();
        int ticketCountBefore = await _context.Tickets.CountAsync();
        _context.ChangeTracker.Clear();

        var result = await Split(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold()).Handle(
            Command(destinationTableId: otherTable.Id, movedGuests: 2),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitDifferentArea");
        (await _context.Tickets.CountAsync()).Should().Be(ticketCountBefore);
        (await _context.TicketTableAssignments.CountAsync(x => x.TicketId == _sourceTicketId))
            .Should().Be(2);
    }

    [Fact]
    public async Task EmptyHeldTable_RejectsWithoutMutation()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                _tableC, null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Rpom.Domain.Reservation.ReservationErrors.TableHeld));

        var result = await Split(TicketTableMode.Restaurant, hold).Handle(
            Command(destinationTableId: _tableC, movedGuests: 2),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.TableHeld");
        (await _context.Tickets.CountAsync()).Should().Be(1);
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.GuestCount).SingleAsync())
            .Should().Be(4);
        (await _context.TicketTableAssignments.AnyAsync(x => x.TableId == _tableC)).Should().BeFalse();
    }

    [Fact]
    public async Task InvalidMovedGuestCounts_RejectWithoutMutation()
    {
        short?[] invalid = [null, 0, 4, 5];
        foreach (short? movedGuests in invalid)
        {
            var result = await Split(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold()).Handle(
                Command(destinationTableId: _tableC, movedGuests: movedGuests),
                CancellationToken.None);

            result.IsFailure.Should().BeTrue();
            result.Error.Code.Should().Be(movedGuests is null
                ? "Ticket.SplitMovedGuestCountRequired"
                : "Ticket.SplitMovedGuestCountInvalid");
        }

        (await _context.Tickets.CountAsync()).Should().Be(1);
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.GuestCount).SingleAsync())
            .Should().Be(4);
    }

    [Fact]
    public async Task OneGuestSource_RejectsRestaurantSplit()
    {
        Ticket source = await _context.Tickets.SingleAsync(x => x.Id == _sourceTicketId);
        source.GuestCount = 1;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var result = await Split(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold()).Handle(
            Command(destinationTableId: _tableC, movedGuests: 1),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitMovedGuestCountInvalid");
    }

    [Fact]
    public async Task ExistingDestinationTicket_RejectsInRestaurantMode()
    {
        long destinationTicketId = await SeedDestinationTicketAsync(_tableC);
        var command = new SplitT.Command(
            _sourceTicketId,
            destinationTicketId,
            null,
            null,
            2,
            [new SplitT.SplitItemInput(_orderItemId, 1)]);

        var result = await Split(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold())
            .Handle(command, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitRestaurantDestinationTicketNotAllowed");
    }

    [Fact]
    public async Task QuickService_KeepsGuestCountMeaning_AndIgnoresMovedGuestCount()
    {
        TicketTableAssignment secondary = await _context.TicketTableAssignments.SingleAsync(x =>
            x.TicketId == _sourceTicketId && x.TableId == _tableB);
        _context.TicketTableAssignments.Remove(secondary);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var result = await Split(TicketTableMode.QuickService, TicketTableTestDoubles.AllowHold()).Handle(
            new SplitT.Command(
                _sourceTicketId,
                null,
                _tableC,
                3,
                99,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.Tickets.Where(x => x.Id == result.Value.DestinationTicketId)
            .Select(x => x.GuestCount).SingleAsync()).Should().Be(3);
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId)
            .Select(x => x.GuestCount).SingleAsync()).Should().Be(4);
        await AssertPrimaryAsync(result.Value.DestinationTicketId, _tableC);
    }

    [Fact]
    public async Task Preview_ReturnsSameRestaurantGuestValidationError()
    {
        SplitT.Handler split = Split(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold());
        var preview = new PreviewT.Handler(_context, split);

        var result = await preview.Handle(
            new PreviewT.Query(
                _sourceTicketId,
                null,
                _tableC,
                null,
                null,
                [new PreviewT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitMovedGuestCountRequired");
    }

    private SplitT.Command Command(int destinationTableId, short? movedGuests) => new(
        _sourceTicketId,
        null,
        destinationTableId,
        null,
        movedGuests,
        [new SplitT.SplitItemInput(_orderItemId, 1)]);

    private SplitT.Handler Split(TicketTableMode mode, IReservationHoldGuard holdGuard) => new(
        _context,
        CurrentStaff(),
        Clock(),
        OperationGuard(),
        Config(),
        Recompute(),
        RefreshPayments(),
        Version(),
        ModeService(mode),
        new PostgresTableRowLockService(_context),
        holdGuard);

    private async Task SeedSourceAsync()
    {
        var role = new Role
        {
            Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true,
            CreatedAt = _now, UpdatedAt = _now
        };
        var staff = new StaffAccount
        {
            Username = "cashier", PasswordHash = "hash", FullName = "Thu ngân", Role = role,
            IsActive = true, IsLocked = false, CreatedAt = _now, UpdatedAt = _now
        };
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var area = new Area
        {
            Counter = counter, Name = "Khu A", IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m,
            CreatedAt = _now, UpdatedAt = _now
        };
        var tableA = NewTable(area, "A01");
        var tableB = NewTable(area, "A02");
        var tableC = NewTable(area, "A03");
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        var uom = new Uom { Code = "phan", Name = "Phần", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var item = new Item
        {
            Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 8m,
            IsStockable = false, IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(role, staff, counter, area, tableA, tableB, tableC, shift, uom, item);
        await _context.SaveChangesAsync();
        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();
        var source = NewTicket("T-SOURCE", tableA.Id, area.Id, counter.Id, drawer.Id, shift.Id, 4);
        _context.Tickets.Add(source);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.AddRange(
            new TicketTableAssignment { TicketId = source.Id, TableId = tableA.Id, IsPrimary = true, AssignedAt = _now },
            new TicketTableAssignment { TicketId = source.Id, TableId = tableB.Id, IsPrimary = false, AssignedAt = _now });
        var order = new Order
        {
            TicketId = source.Id, OrderNumber = 1, Status = OrderStatus.Done, SentAt = _now,
            CreatedByStaffId = staff.Id, CreatedAt = _now, UpdatedAt = _now
        };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();
        var orderItem = new OrderItem
        {
            OrderId = order.Id, TicketId = source.Id, ItemId = item.Id, ItemCode = item.Code,
            ItemName = item.Name, UomId = uom.Id, UomCode = uom.Code, UomName = uom.Name,
            Quantity = 2, UnitPrice = 50_000m, LineSubtotal = 100_000m, LineTotal = 108_000m,
            VatPercent = 8m, Status = OrderItemStatus.Done, SentAt = _now, DoneAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.OrderItems.Add(orderItem);
        tableA.Status = TableStatus.Occupied;
        tableB.Status = TableStatus.Occupied;
        await _context.SaveChangesAsync();
        _staffId = staff.Id;
        _tableA = tableA.Id;
        _tableB = tableB.Id;
        _tableC = tableC.Id;
        _sourceTicketId = source.Id;
        _orderItemId = orderItem.Id;
        _context.ChangeTracker.Clear();
    }

    private async Task<long> SeedDestinationTicketAsync(int tableId)
    {
        Ticket source = await _context.Tickets.AsNoTracking().SingleAsync(x => x.Id == _sourceTicketId);
        var destination = NewTicket(
            "T-DESTINATION", tableId, source.AreaId, source.CounterId,
            source.CashDrawerSessionId, source.ShiftId, 1);
        _context.Tickets.Add(destination);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = destination.Id, TableId = tableId, IsPrimary = true, AssignedAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        return destination.Id;
    }

    private Ticket NewTicket(
        string code, int tableId, int areaId, int counterId, long drawerId, int shiftId, short guests) => new()
    {
        Code = code, TableId = tableId, AreaId = areaId, CounterId = counterId,
        CashDrawerSessionId = drawerId, ShiftId = shiftId, GuestCount = guests,
        Status = TicketStatus.Open, OpenedAt = _now, CreatedAt = _now, UpdatedAt = _now
    };

    private Table NewTable(Area area, string code) => new()
    {
        Area = area, Code = code, SeatCount = 4, Status = TableStatus.Available,
        IsActive = true, CreatedAt = _now, UpdatedAt = _now
    };

    private async Task AssertGuestsAsync(long destinationTicketId, short sourceGuests, short destinationGuests)
    {
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.GuestCount).SingleAsync())
            .Should().Be(sourceGuests);
        (await _context.Tickets.Where(x => x.Id == destinationTicketId).Select(x => x.GuestCount).SingleAsync())
            .Should().Be(destinationGuests);
    }

    private async Task AssertPrimaryAsync(long ticketId, int tableId)
    {
        var primary = await _context.TicketTableAssignments.AsNoTracking().SingleAsync(x =>
            x.TicketId == ticketId && x.IsPrimary);
        primary.TableId.Should().Be(tableId);
        (await _context.Tickets.Where(x => x.Id == ticketId).Select(x => x.TableId).SingleAsync())
            .Should().Be(tableId);
    }

    private ICurrentStaff CurrentStaff()
    {
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(_staffId);
        return staff;
    }

    private IDateTimeProvider Clock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        return clock;
    }

    private static ITicketTableModeService ModeService(TicketTableMode mode)
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);
        return service;
    }

    private static ITableOperationGuard OperationGuard()
    {
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        return guard;
    }

    private static IConfigValueService Config() => Substitute.For<IConfigValueService>();
    private static ITicketRecomputeService Recompute() => Substitute.For<ITicketRecomputeService>();
    private static IRefreshPaymentTotalsService RefreshPayments() => Substitute.For<IRefreshPaymentTotalsService>();
    private static IVersionService Version() => Substitute.For<IVersionService>();
}
