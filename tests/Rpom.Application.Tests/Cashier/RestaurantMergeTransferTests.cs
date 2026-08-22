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
using Rpom.Application.Cashier.MergeTicket;
using Rpom.Application.Cashier.TransferTable;
using Rpom.Application.Configuration;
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

public sealed class RestaurantMergeTransferTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;
    private int _tableA;
    private int _tableB;
    private int _tableC;
    private int _tableD;
    private int _tableOtherArea;
    private long _sourceTicketId;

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
    public async Task RestaurantMerge_MovesEverySourceTableAsDestinationSecondary()
    {
        long destinationId = await SeedTicketAsync("T-DEST", _tableD, addPrimaryAssignment: true);
        await SeedActiveHoldAfterOwnershipAsync(_tableB);

        var result = await Merge(TicketTableMode.Restaurant).Handle(
            new MergeTicket.Command(_sourceTicketId, destinationId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.TicketTableAssignments.CountAsync(x => x.TicketId == _sourceTicketId)).Should().Be(0);
        var destinationAssignments = await _context.TicketTableAssignments.AsNoTracking()
            .Where(x => x.TicketId == destinationId)
            .OrderBy(x => x.TableId)
            .ToListAsync();
        destinationAssignments.Should().HaveCount(4);
        destinationAssignments.Should().ContainSingle(x => x.IsPrimary && x.TableId == _tableD);
        destinationAssignments.Where(x => !x.IsPrimary).Select(x => x.TableId)
            .Should().BeEquivalentTo([_tableA, _tableB, _tableC]);
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.Status).SingleAsync())
            .Should().Be(TicketStatus.Cancelled);
        (await StatusesAsync(_tableA, _tableB, _tableC, _tableD))
            .Should().OnlyContain(status => status == TableStatus.Occupied);
    }

    [Fact]
    public async Task RestaurantMerge_CrossArea_RejectsWithoutMutation()
    {
        long destinationId = await SeedTicketAsync("T-OTHER-AREA", _tableOtherArea, addPrimaryAssignment: true);

        var result = await Merge(TicketTableMode.Restaurant).Handle(
            new MergeTicket.Command(_sourceTicketId, destinationId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.MergeDifferentArea");
        await AssertOriginalOwnershipAsync();
        (await _context.Tickets.Where(x => x.Id == destinationId).Select(x => x.Status).SingleAsync())
            .Should().Be(TicketStatus.Open);
    }

    [Fact]
    public async Task RestaurantTransfer_ReplacesPrimaryAndKeepsSecondariesAndMovesLock()
    {
        var result = await Transfer(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold())
            .Handle(new TransferTable.Command(_sourceTicketId, _tableD), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var assignments = await _context.TicketTableAssignments.AsNoTracking()
            .Where(x => x.TicketId == _sourceTicketId)
            .OrderBy(x => x.TableId)
            .ToListAsync();
        assignments.Should().HaveCount(3);
        assignments.Should().ContainSingle(x => x.IsPrimary && x.TableId == _tableD);
        assignments.Where(x => !x.IsPrimary).Select(x => x.TableId)
            .Should().BeEquivalentTo([_tableB, _tableC]);
        (await StatusAsync(_tableA)).Should().Be(TableStatus.Available);
        (await StatusAsync(_tableD)).Should().Be(TableStatus.Occupied);
        (await _context.TableLocks.AnyAsync(x => x.TableId == _tableA)).Should().BeFalse();
        (await _context.TableLocks.AnyAsync(x => x.TableId == _tableD && x.StaffAccountId == _staffId))
            .Should().BeTrue();
    }

    [Fact]
    public async Task RestaurantTransfer_DifferentAreaWithSecondaries_RejectsAtomically()
    {
        var result = await Transfer(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold())
            .Handle(new TransferTable.Command(_sourceTicketId, _tableOtherArea), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.TransferWouldCrossArea");
        await AssertOriginalOwnershipAsync();
    }

    [Fact]
    public async Task RestaurantTransfer_OneTable_UsesExistingTransferRules()
    {
        List<TicketTableAssignment> secondaries = await _context.TicketTableAssignments
            .Where(x => x.TicketId == _sourceTicketId && !x.IsPrimary)
            .ToListAsync();
        _context.TicketTableAssignments.RemoveRange(secondaries);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var result = await Transfer(TicketTableMode.Restaurant, TicketTableTestDoubles.AllowHold())
            .Handle(new TransferTable.Command(_sourceTicketId, _tableD), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.TicketTableAssignments.AsNoTracking()
            .Where(x => x.TicketId == _sourceTicketId)
            .ToListAsync()).Should().ContainSingle(x => x.IsPrimary && x.TableId == _tableD);
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.TableId).SingleAsync())
            .Should().Be(_tableD);
        (await StatusAsync(_tableA)).Should().Be(TableStatus.Available);
        (await StatusAsync(_tableD)).Should().Be(TableStatus.Occupied);
    }

    [Fact]
    public async Task RestaurantTransfer_SecondaryAddedAfterDiscovery_RejectsStaleLockSet()
    {
        Area area = await _context.Areas.SingleAsync(x => x.Name == "Khu A");
        var newlyAddedSecondary = NewTable(area, "A05");
        _context.Tables.Add(newlyAddedSecondary);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        var rowLock = new CallbackRowLockService(async () =>
        {
            _context.TicketTableAssignments.Add(Assignment(
                _sourceTicketId, newlyAddedSecondary.Id, primary: false));
            Table table = await _context.Tables.SingleAsync(x => x.Id == newlyAddedSecondary.Id);
            table.Status = TableStatus.Occupied;
            await _context.SaveChangesAsync();
            _context.ChangeTracker.Clear();
        });

        var result = await Transfer(
                TicketTableMode.Restaurant,
                TicketTableTestDoubles.AllowHold(),
                rowLock)
            .Handle(new TransferTable.Command(_sourceTicketId, _tableD), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.TableOwnershipChanged");
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.TableId).SingleAsync())
            .Should().Be(_tableA);
    }

    [Fact]
    public async Task Transfer_ActiveTargetHold_RejectsWithoutChangingPrimary()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                _tableD, null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(ReservationErrors.TableHeld));

        var result = await Transfer(TicketTableMode.Restaurant, hold)
            .Handle(new TransferTable.Command(_sourceTicketId, _tableD), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.TableHeld");
        await AssertOriginalOwnershipAsync();
    }

    [Fact]
    public async Task QuickServiceTransfer_OldTableRemainsOccupiedWhenAnotherOwnerExists()
    {
        List<TicketTableAssignment> secondaries = await _context.TicketTableAssignments
            .Where(x => x.TicketId == _sourceTicketId && !x.IsPrimary)
            .ToListAsync();
        _context.TicketTableAssignments.RemoveRange(secondaries);
        await _context.SaveChangesAsync();
        await SeedTicketAsync("T-SHARED", _tableA, addPrimaryAssignment: true);
        _context.ChangeTracker.Clear();

        var result = await Transfer(TicketTableMode.QuickService, TicketTableTestDoubles.AllowHold())
            .Handle(new TransferTable.Command(_sourceTicketId, _tableD), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await StatusAsync(_tableA)).Should().Be(TableStatus.Occupied);
        (await _context.TicketTableAssignments.CountAsync(x => x.TableId == _tableA)).Should().Be(1);
    }

    private MergeTicket.Handler Merge(TicketTableMode mode) => new(
        _context, CurrentStaff(), Clock(), OperationGuard(), Config(), Recompute(), Refresh(), Version(),
        ModeService(mode), new PostgresTableRowLockService(_context));

    private TransferTable.Handler Transfer(
        TicketTableMode mode,
        IReservationHoldGuard hold,
        ITableRowLockService? rowLock = null) => new(
        _context, CurrentStaff(), Clock(), OperationGuard(), Recompute(), Config(), Version(),
        ModeService(mode), rowLock ?? new PostgresTableRowLockService(_context), hold);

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
        var areaA = new Area
        {
            Counter = counter, Name = "Khu A", IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m,
            CreatedAt = _now, UpdatedAt = _now
        };
        var areaB = new Area
        {
            Counter = counter, Name = "Khu B", IsActive = true,
            ServiceChargePercent = 10m, ServiceChargeVatPercent = 8m,
            CreatedAt = _now, UpdatedAt = _now
        };
        var a = NewTable(areaA, "A01");
        var b = NewTable(areaA, "A02");
        var c = NewTable(areaA, "A03");
        var d = NewTable(areaA, "A04");
        var other = NewTable(areaB, "B01");
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(role, staff, counter, areaA, areaB, a, b, c, d, other, shift);
        await _context.SaveChangesAsync();
        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();
        var source = NewTicket("T-SOURCE", a.Id, areaA.Id, counter.Id, drawer.Id, shift.Id);
        _context.Tickets.Add(source);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.AddRange(
            Assignment(source.Id, a.Id, true),
            Assignment(source.Id, b.Id, false),
            Assignment(source.Id, c.Id, false));
        a.Status = b.Status = c.Status = TableStatus.Occupied;
        _context.TableLocks.Add(new TableLock
        {
            TableId = a.Id, StaffAccountId = staff.Id, StaffName = staff.FullName,
            AcquiredAt = _now, LastHeartbeatAt = _now
        });
        await _context.SaveChangesAsync();
        _staffId = staff.Id;
        _tableA = a.Id;
        _tableB = b.Id;
        _tableC = c.Id;
        _tableD = d.Id;
        _tableOtherArea = other.Id;
        _sourceTicketId = source.Id;
        _context.ChangeTracker.Clear();
    }

    private async Task<long> SeedTicketAsync(string code, int tableId, bool addPrimaryAssignment)
    {
        Table table = await _context.Tables.AsNoTracking().SingleAsync(x => x.Id == tableId);
        Area area = await _context.Areas.AsNoTracking().SingleAsync(x => x.Id == table.AreaId);
        Counter counter = await _context.Counters.AsNoTracking().SingleAsync(x => x.Id == area.CounterId);
        CashDrawerSession drawer = await _context.CashDrawerSessions.AsNoTracking().SingleAsync();
        Shift shift = await _context.Shifts.AsNoTracking().SingleAsync();
        var ticket = NewTicket(code, tableId, area.Id, counter.Id, drawer.Id, shift.Id);
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        if (addPrimaryAssignment)
        {
            _context.TicketTableAssignments.Add(Assignment(ticket.Id, tableId, true));
            Table trackedTable = await _context.Tables.SingleAsync(x => x.Id == tableId);
            trackedTable.Status = TableStatus.Occupied;
            await _context.SaveChangesAsync();
        }
        _context.ChangeTracker.Clear();
        return ticket.Id;
    }

    private Ticket NewTicket(string code, int tableId, int areaId, int counterId, long drawerId, int shiftId) => new()
    {
        Code = code, TableId = tableId, AreaId = areaId, CounterId = counterId,
        CashDrawerSessionId = drawerId, ShiftId = shiftId, GuestCount = 2,
        Status = TicketStatus.Open, OpenedAt = _now, CreatedAt = _now, UpdatedAt = _now
    };

    private TicketTableAssignment Assignment(long ticketId, int tableId, bool primary) => new()
    {
        TicketId = ticketId, TableId = tableId, IsPrimary = primary, AssignedAt = _now
    };

    private Table NewTable(Area area, string code) => new()
    {
        Area = area, Code = code, SeatCount = 4, Status = TableStatus.Available,
        IsActive = true, CreatedAt = _now, UpdatedAt = _now
    };

    private async Task AssertOriginalOwnershipAsync()
    {
        var assignments = await _context.TicketTableAssignments.AsNoTracking()
            .Where(x => x.TicketId == _sourceTicketId)
            .ToListAsync();
        assignments.Should().HaveCount(3);
        assignments.Should().ContainSingle(x => x.IsPrimary && x.TableId == _tableA);
        (await _context.Tickets.Where(x => x.Id == _sourceTicketId).Select(x => x.TableId).SingleAsync())
            .Should().Be(_tableA);
    }

    private async Task<string> StatusAsync(int tableId) => await _context.Tables.AsNoTracking()
        .Where(x => x.Id == tableId).Select(x => x.Status).SingleAsync();

    private async Task<List<string>> StatusesAsync(params int[] tableIds) => await _context.Tables.AsNoTracking()
        .Where(x => tableIds.Contains(x.Id)).Select(x => x.Status).ToListAsync();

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

    private TableOperationGuard OperationGuard() => new(_context, Clock(), Config());

    private static ITicketTableModeService ModeService(TicketTableMode mode)
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);
        return service;
    }

    private static IConfigValueService Config()
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.TableLockTtlSeconds, Arg.Any<CancellationToken>()).Returns("60");
        config.GetAsync(ConfigCodes.TransferUseTargetAreaServiceCharge, Arg.Any<CancellationToken>()).Returns("true");
        return config;
    }

    private static ITicketRecomputeService Recompute() => Substitute.For<ITicketRecomputeService>();
    private static IRefreshPaymentTotalsService Refresh() => Substitute.For<IRefreshPaymentTotalsService>();
    private static IVersionService Version() => Substitute.For<IVersionService>();

    private async Task SeedActiveHoldAfterOwnershipAsync(int tableId)
    {
        Counter counter = await _context.Counters.SingleAsync();
        StaffAccount staff = await _context.StaffAccounts.SingleAsync(x => x.Id == _staffId);
        Table table = await _context.Tables.SingleAsync(x => x.Id == tableId);
        var reservation = new Rpom.Domain.Reservation.Reservation
        {
            Code = $"R-HOLD-{tableId}",
            Counter = counter,
            CustomerName = "Khách đặt sau",
            CustomerPhone = "0900000000",
            GuestCount = 2,
            TargetTime = _now,
            Status = ReservationStatus.Booked,
            CreatedByStaff = staff,
            CreatedAt = _now,
            UpdatedAt = _now,
            ReservationTables = [new ReservationTable { Table = table, CreatedAt = _now }]
        };
        _context.Reservations.Add(reservation);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private sealed class CallbackRowLockService(Func<Task> callback) : ITableRowLockService
    {
        public Task LockAsync(IEnumerable<int> tableIds, CancellationToken ct) => callback();
    }
}
