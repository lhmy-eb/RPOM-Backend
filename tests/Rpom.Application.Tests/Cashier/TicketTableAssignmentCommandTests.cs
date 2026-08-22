using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.AddTicketTable;
using Rpom.Application.Cashier.ReleaseTicketTable;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class TicketTableAssignmentCommandTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;
    private int _primaryTableId;
    private int _sameAreaTableId;
    private int _otherAreaTableId;
    private int _unownedTableId;
    private long _ticketId;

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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Add_SameAreaEmptyTable_SucceedsWithoutChangingTicketBusinessValues()
    {
        Ticket before = await TicketAsync();

        var result = await AddHandler(TicketTableMode.Restaurant, AllowHold())
            .Handle(new AddTicketTable.Command(_ticketId, _sameAreaTableId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var assignment = await _context.TicketTableAssignments.AsNoTracking().SingleAsync(x =>
            x.TicketId == _ticketId && x.TableId == _sameAreaTableId);
        assignment.IsPrimary.Should().BeFalse();
        (await TableStatusAsync(_sameAreaTableId)).Should().Be(TableStatus.Occupied);
        Ticket after = await TicketAsync();
        after.TableId.Should().Be(before.TableId);
        after.GuestCount.Should().Be(before.GuestCount);
        after.Subtotal.Should().Be(before.Subtotal);
        after.TotalAmount.Should().Be(before.TotalAmount);
    }

    [Fact]
    public async Task Add_CrossArea_Rejects()
    {
        var result = await AddHandler(TicketTableMode.Restaurant, AllowHold())
            .Handle(new AddTicketTable.Command(_ticketId, _otherAreaTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.DifferentArea");
        await AssertNotAssignedAsync(_otherAreaTableId);
    }

    [Fact]
    public async Task Add_OccupiedTarget_Rejects()
    {
        await SeedOtherOwnerAsync(_sameAreaTableId);

        var result = await AddHandler(TicketTableMode.Restaurant, AllowHold())
            .Handle(new AddTicketTable.Command(_ticketId, _sameAreaTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.TargetOccupied");
        (await _context.TicketTableAssignments.CountAsync(x =>
            x.TableId == _sameAreaTableId && x.TicketId == _ticketId)).Should().Be(0);
    }

    [Fact]
    public async Task Add_HeldTarget_Rejects()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                _sameAreaTableId,
                null,
                Arg.Any<CancellationToken>())
            .Returns(Result.Failure(ReservationErrors.TableHeld));

        var result = await AddHandler(TicketTableMode.Restaurant, hold)
            .Handle(new AddTicketTable.Command(_ticketId, _sameAreaTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.TableHeld");
        await AssertNotAssignedAsync(_sameAreaTableId);
    }

    [Fact]
    public async Task Add_QuickServiceMode_Rejects()
    {
        var result = await AddHandler(TicketTableMode.QuickService, AllowHold())
            .Handle(new AddTicketTable.Command(_ticketId, _sameAreaTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.RestaurantModeRequired");
        await AssertNotAssignedAsync(_sameAreaTableId);
    }

    [Fact]
    public async Task Add_PrimaryTransferredAfterDiscovery_RejectsStaleLockSet()
    {
        var result = await AddHandler(
                TicketTableMode.Restaurant,
                AllowHold(),
                new CallbackRowLockService(SimulatePrimaryTransferAsync))
            .Handle(new AddTicketTable.Command(_ticketId, _sameAreaTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.TableOwnershipChanged");
        await AssertNotAssignedAsync(_sameAreaTableId);
    }

    [Fact]
    public async Task Release_Secondary_SucceedsAndRefreshesStatus()
    {
        await SeedSecondaryAsync(_sameAreaTableId);

        var result = await ReleaseHandler(TicketTableMode.Restaurant)
            .Handle(new ReleaseTicketTable.Command(_ticketId, _sameAreaTableId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await AssertNotAssignedAsync(_sameAreaTableId);
        (await TableStatusAsync(_sameAreaTableId)).Should().Be(TableStatus.Available);
        (await _context.TicketTableAssignments.CountAsync(x => x.TicketId == _ticketId && x.IsPrimary))
            .Should().Be(1);
    }

    [Fact]
    public async Task Release_Primary_Rejects()
    {
        var result = await ReleaseHandler(TicketTableMode.Restaurant)
            .Handle(new ReleaseTicketTable.Command(_ticketId, _primaryTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.CannotReleasePrimary");
        (await _context.TicketTableAssignments.AnyAsync(x =>
            x.TicketId == _ticketId && x.TableId == _primaryTableId)).Should().BeTrue();
    }

    [Fact]
    public async Task Release_TableNotOwnedByTicket_Rejects()
    {
        var result = await ReleaseHandler(TicketTableMode.Restaurant)
            .Handle(new ReleaseTicketTable.Command(_ticketId, _unownedTableId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.AssignmentNotFound");
    }

    private AddTicketTable.Handler AddHandler(
        TicketTableMode mode,
        IReservationHoldGuard holdGuard,
        ITableRowLockService? rowLock = null) => new(
        _context,
        CurrentStaff(),
        Clock(),
        OperationGuard(),
        ModeService(mode),
        rowLock ?? new PostgresTableRowLockService(_context),
        holdGuard,
        VersionService());

    private ReleaseTicketTable.Handler ReleaseHandler(TicketTableMode mode) => new(
        _context,
        CurrentStaff(),
        Clock(),
        OperationGuard(),
        ModeService(mode),
        new PostgresTableRowLockService(_context),
        VersionService());

    private async Task SeedAsync()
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
        var areaA = new Area { Counter = counter, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var areaB = new Area { Counter = counter, Name = "Khu B", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var primary = NewTable(areaA, "A01");
        var sameArea = NewTable(areaA, "A02");
        var unowned = NewTable(areaA, "A03");
        var otherArea = NewTable(areaB, "B01");
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(role, staff, counter, areaA, areaB, primary, sameArea, unowned, otherArea, shift);
        await _context.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();

        var ticket = NewTicket("T-OWNER-1", primary, areaA, counter, drawer, shift);
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = ticket.Id, TableId = primary.Id, IsPrimary = true, AssignedAt = _now
        });
        primary.Status = TableStatus.Occupied;
        await _context.SaveChangesAsync();

        _staffId = staff.Id;
        _primaryTableId = primary.Id;
        _sameAreaTableId = sameArea.Id;
        _otherAreaTableId = otherArea.Id;
        _unownedTableId = unowned.Id;
        _ticketId = ticket.Id;
        _context.ChangeTracker.Clear();
    }

    private async Task SeedOtherOwnerAsync(int tableId)
    {
        Table table = await _context.Tables.AsNoTracking().SingleAsync(x => x.Id == tableId);
        Area area = await _context.Areas.AsNoTracking().SingleAsync(x => x.Id == table.AreaId);
        Counter counter = await _context.Counters.AsNoTracking().SingleAsync(x => x.Id == area.CounterId);
        CashDrawerSession drawer = await _context.CashDrawerSessions.AsNoTracking().SingleAsync();
        Shift shift = await _context.Shifts.AsNoTracking().SingleAsync();
        var ticket = NewTicket("T-OWNER-2", table, area, counter, drawer, shift);
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = ticket.Id, TableId = tableId, IsPrimary = true, AssignedAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private async Task SeedSecondaryAsync(int tableId)
    {
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = _ticketId, TableId = tableId, IsPrimary = false, AssignedAt = _now
        });
        Table table = await _context.Tables.SingleAsync(x => x.Id == tableId);
        table.Status = TableStatus.Occupied;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private Ticket NewTicket(
        string code,
        Table table,
        Area area,
        Counter counter,
        CashDrawerSession drawer,
        Shift shift) => new()
    {
        Code = code,
        TableId = table.Id,
        AreaId = area.Id,
        CounterId = counter.Id,
        CashDrawerSessionId = drawer.Id,
        ShiftId = shift.Id,
        Status = TicketStatus.Open,
        GuestCount = 4,
        Subtotal = 200_000m,
        TotalAmount = 216_000m,
        OpenedAt = _now,
        CreatedAt = _now,
        UpdatedAt = _now
    };

    private Table NewTable(Area area, string code) => new()
    {
        Area = area, Code = code, SeatCount = 4, Status = TableStatus.Available,
        IsActive = true, CreatedAt = _now, UpdatedAt = _now
    };

    private async Task<Ticket> TicketAsync() => await _context.Tickets
        .AsNoTracking()
        .SingleAsync(x => x.Id == _ticketId);

    private async Task<string> TableStatusAsync(int tableId) => await _context.Tables
        .AsNoTracking()
        .Where(x => x.Id == tableId)
        .Select(x => x.Status)
        .SingleAsync();

    private async Task AssertNotAssignedAsync(int tableId) =>
        (await _context.TicketTableAssignments.AnyAsync(x => x.TicketId == _ticketId && x.TableId == tableId))
        .Should().BeFalse();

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

    private static IReservationHoldGuard AllowHold() => TicketTableTestDoubles.AllowHold();
    private static IVersionService VersionService() => Substitute.For<IVersionService>();

    private async Task SimulatePrimaryTransferAsync()
    {
        Ticket ticket = await _context.Tickets.SingleAsync(x => x.Id == _ticketId);
        TicketTableAssignment oldPrimary = await _context.TicketTableAssignments.SingleAsync(x =>
            x.TicketId == _ticketId && x.IsPrimary);
        _context.TicketTableAssignments.Remove(oldPrimary);
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = _ticketId,
            TableId = _unownedTableId,
            IsPrimary = true,
            AssignedAt = _now
        });
        ticket.TableId = _unownedTableId;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private sealed class CallbackRowLockService(Func<Task> callback) : ITableRowLockService
    {
        public Task LockAsync(IEnumerable<int> tableIds, CancellationToken ct) => callback();
    }
}
