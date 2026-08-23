using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Access;
using Rpom.Application.Cashier.CancelTicket;
using Rpom.Application.Cashier.CloseTicket;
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

public sealed class TicketEndOwnershipTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;
    private int _managerId;
    private int _reasonId;
    private int[] _tableIds = [];
    private int _transferTargetTableId;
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
    public async Task Close_ReleasesAllOwnership_AndSnapshotsEveryTable()
    {
        await SeedActiveHoldAfterOwnershipAsync(_tableIds[1]);

        var result = await Close().Handle(new CloseTicket.Command(_ticketId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.TicketTableAssignments.CountAsync(x => x.TicketId == _ticketId)).Should().Be(0);
        (await StatusesAsync()).Should().OnlyContain(x => x == TableStatus.Available);
        TicketInvoice invoice = await _context.TicketInvoices.AsNoTracking().SingleAsync(x => x.TicketId == _ticketId);
        invoice.TableId.Should().Be(_tableIds[0]);
        var snapshots = await _context.TicketInvoiceTables.AsNoTracking()
            .Where(x => x.TicketInvoiceId == invoice.Id)
            .OrderBy(x => x.TableId)
            .ToListAsync();
        snapshots.Should().HaveCount(3);
        snapshots.Should().ContainSingle(x => x.IsPrimary && x.TableId == _tableIds[0]);
        snapshots.Select(x => x.TableCode).Should().BeEquivalentTo(["A01", "A02", "A03"]);
    }

    [Fact]
    public async Task Cancel_ReleasesAllOwnership_AndWritesImmutableTableAuditSnapshotsWithoutInvoice()
    {
        await SeedActiveHoldAfterOwnershipAsync(_tableIds[1]);

        var result = await Cancel().Handle(
            new CancelTicket.Command(_ticketId, _managerId, _reasonId, "Khách rời đi"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.TicketTableAssignments.CountAsync(x => x.TicketId == _ticketId)).Should().Be(0);
        (await StatusesAsync()).Should().OnlyContain(x => x == TableStatus.Available);
        (await _context.TicketInvoices.AnyAsync(x => x.TicketId == _ticketId)).Should().BeFalse();
        var snapshots = await _context.AuditLogs.AsNoTracking()
            .Where(x => x.EntityId == _ticketId && x.Action == "CANCEL_TABLE_SNAPSHOT")
            .OrderBy(x => x.Summary)
            .Select(x => x.Summary)
            .ToListAsync();
        snapshots.Should().HaveCount(3);
        snapshots.Should().Contain(summary => summary!.Contains($"id={_tableIds[0]}") && summary.Contains("A01") && summary.Contains("PRIMARY"));
        snapshots.Should().Contain(summary => summary!.Contains($"id={_tableIds[1]}") && summary.Contains("A02") && summary.Contains("SECONDARY"));
        snapshots.Should().Contain(summary => summary!.Contains($"id={_tableIds[2]}") && summary.Contains("A03") && summary.Contains("SECONDARY"));
    }

    [Fact]
    public async Task Close_PrimaryTransferredAfterDiscovery_RejectsStaleLockSet()
    {
        var result = await Close(new CallbackRowLockService(SimulatePrimaryTransferAsync))
            .Handle(new CloseTicket.Command(_ticketId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.TableOwnershipChanged");
        (await _context.Tickets.Where(x => x.Id == _ticketId).Select(x => x.Status).SingleAsync())
            .Should().Be(TicketStatus.Open);
    }

    [Fact]
    public async Task Cancel_PrimaryTransferredAfterDiscovery_RejectsStaleLockSet()
    {
        var result = await Cancel(new CallbackRowLockService(SimulatePrimaryTransferAsync)).Handle(
            new CancelTicket.Command(_ticketId, _managerId, _reasonId, "Khách rời đi"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.TableOwnershipChanged");
        (await _context.Tickets.Where(x => x.Id == _ticketId).Select(x => x.Status).SingleAsync())
            .Should().Be(TicketStatus.Open);
    }

    private CloseTicket.Handler Close(ITableRowLockService? rowLock = null) => new(
        _context,
        CurrentStaff(),
        Clock(),
        new TableOperationGuard(_context, Clock(), Config()),
        Version(),
        Substitute.For<IPrintJobEnqueuer>(),
        Config(),
        rowLock ?? new PostgresTableRowLockService(_context));

    private CancelTicket.Handler Cancel(ITableRowLockService? rowLock = null) => new(
        _context,
        CurrentStaff(),
        Clock(),
        new TableOperationGuard(_context, Clock(), Config()),
        Version(),
        rowLock ?? new PostgresTableRowLockService(_context));

    private async Task SeedAsync()
    {
        var cashierRole = new Role
        {
            Code = Roles.Cashier, Name = "Cashier", IsSystemRole = true, IsActive = true,
            CreatedAt = _now, UpdatedAt = _now
        };
        var managerRole = new Role
        {
            Code = Roles.Manager, Name = "Manager", IsSystemRole = true, IsActive = true,
            CreatedAt = _now, UpdatedAt = _now
        };
        var cashier = new StaffAccount
        {
            Username = "cashier", PasswordHash = "hash", FullName = "Thu ngân", Role = cashierRole,
            IsActive = true, IsLocked = false, CreatedAt = _now, UpdatedAt = _now
        };
        var manager = new StaffAccount
        {
            Username = "manager", PasswordHash = "hash", FullName = "Quản lý", Role = managerRole,
            IsActive = true, IsLocked = false, CreatedAt = _now, UpdatedAt = _now
        };
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var area = new Area { Counter = counter, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var tables = new[]
        {
            NewTable(area, "A01"), NewTable(area, "A02"), NewTable(area, "A03"), NewTable(area, "A04")
        };
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        var reason = new CancellationReason
        {
            Code = "LEFT", Name = "Khách rời đi", IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(cashierRole, managerRole, cashier, manager, counter, area, shift, reason);
        _context.AddRange(tables);
        await _context.SaveChangesAsync();
        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = cashier.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();
        var ticket = new Ticket
        {
            Code = "T-END-1", TableId = tables[0].Id, AreaId = area.Id, CounterId = counter.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id, GuestCount = 6,
            Status = TicketStatus.Open, TotalAmount = 0m, PaidAmount = 0m,
            OpenedAt = _now, CreatedAt = _now, UpdatedAt = _now
        };
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.AddRange(
            new TicketTableAssignment { TicketId = ticket.Id, TableId = tables[0].Id, IsPrimary = true, AssignedAt = _now },
            new TicketTableAssignment { TicketId = ticket.Id, TableId = tables[1].Id, IsPrimary = false, AssignedAt = _now },
            new TicketTableAssignment { TicketId = ticket.Id, TableId = tables[2].Id, IsPrimary = false, AssignedAt = _now });
        foreach (Table table in tables) table.Status = TableStatus.Occupied;
        _context.TableLocks.Add(new TableLock
        {
            TableId = tables[0].Id, StaffAccountId = cashier.Id, StaffName = cashier.FullName,
            AcquiredAt = _now, LastHeartbeatAt = _now
        });
        await _context.SaveChangesAsync();
        _staffId = cashier.Id;
        _managerId = manager.Id;
        _reasonId = reason.Id;
        _tableIds = tables.Take(3).Select(x => x.Id).ToArray();
        _transferTargetTableId = tables[3].Id;
        _ticketId = ticket.Id;
        _context.ChangeTracker.Clear();
    }

    private Table NewTable(Area area, string code) => new()
    {
        Area = area, Code = code, SeatCount = 4, Status = TableStatus.Available,
        IsActive = true, CreatedAt = _now, UpdatedAt = _now
    };

    private async Task<List<string>> StatusesAsync() => await _context.Tables.AsNoTracking()
        .Where(x => _tableIds.Contains(x.Id)).OrderBy(x => x.Id).Select(x => x.Status).ToListAsync();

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

    private static IConfigValueService Config()
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.TableLockTtlSeconds, Arg.Any<CancellationToken>()).Returns("60");
        config.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return config;
    }

    private static IVersionService Version() => Substitute.For<IVersionService>();

    private async Task SimulatePrimaryTransferAsync()
    {
        Ticket ticket = await _context.Tickets.SingleAsync(x => x.Id == _ticketId);
        TicketTableAssignment oldPrimary = await _context.TicketTableAssignments.SingleAsync(x =>
            x.TicketId == _ticketId && x.IsPrimary);
        _context.TicketTableAssignments.Remove(oldPrimary);
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = _ticketId,
            TableId = _transferTargetTableId,
            IsPrimary = true,
            AssignedAt = _now
        });
        ticket.TableId = _transferTargetTableId;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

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
