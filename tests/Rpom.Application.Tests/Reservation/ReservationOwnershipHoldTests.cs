using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Cashier;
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
using ReservationEntity = Rpom.Domain.Reservation.Reservation;

namespace Rpom.Application.Tests.Reservation;

public sealed class ReservationOwnershipHoldTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _tableId;
    private long _reservationId;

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
        await SeedReservationAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task ActiveUnrelatedBookedHold_RejectsOwnershipIncrease()
    {
        IReservationHoldGuard guard = HoldGuard();

        var result = await guard.EnsureOwnershipIncreaseAllowedAsync(
            _tableId,
            consumingReservationId: null,
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.TableHeld");
    }

    [Fact]
    public async Task ConsumingReservation_IgnoresItsOwnHold()
    {
        IReservationHoldGuard guard = HoldGuard();

        var result = await guard.EnsureOwnershipIncreaseAllowedAsync(
            _tableId,
            _reservationId,
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task ExpiredBookedRow_DoesNotHoldTable()
    {
        ReservationEntity reservation = await _context.Reservations.SingleAsync(x => x.Id == _reservationId);
        reservation.TargetTime = _now.AddHours(-2);
        await _context.SaveChangesAsync();

        var result = await HoldGuard().EnsureOwnershipIncreaseAllowedAsync(
            _tableId,
            consumingReservationId: null,
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task StatusSynchronizer_DerivesStateFromAssignmentRows()
    {
        Ticket ticket = await SeedTicketAsync();
        var assignment = new TicketTableAssignment
        {
            TicketId = ticket.Id,
            TableId = _tableId,
            IsPrimary = true,
            AssignedAt = _now
        };
        _context.TicketTableAssignments.Add(assignment);
        await _context.SaveChangesAsync();

        await TicketTableStatusSynchronizer.RefreshAsync(
            _context,
            [_tableId],
            _now.AddMinutes(1),
            CancellationToken.None);
        (await TableStateAsync()).Status.Should().Be(TableStatus.Occupied);

        _context.TicketTableAssignments.Remove(assignment);
        await _context.SaveChangesAsync();
        DateTime releasedAt = _now.AddMinutes(2);
        await TicketTableStatusSynchronizer.RefreshAsync(
            _context,
            [_tableId],
            releasedAt,
            CancellationToken.None);

        var released = await TableStateAsync();
        released.Status.Should().Be(TableStatus.Available);
        released.UpdatedAt.Should().Be(releasedAt);
    }

    private IReservationHoldGuard HoldGuard()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.ReservationPreBufferMinutes, Arg.Any<CancellationToken>()).Returns("30");
        config.GetAsync(ConfigCodes.ReservationGracePeriodMinutes, Arg.Any<CancellationToken>()).Returns("30");
        return new ReservationHoldGuard(_context, clock, config);
    }

    private async Task SeedReservationAsync()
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
        var area = new Area { Counter = counter, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var table = new Table
        {
            Area = area, Code = "A01", SeatCount = 4, Status = TableStatus.Available,
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        var reservation = new ReservationEntity
        {
            Code = "R-HOLD-1",
            Counter = counter,
            CustomerName = "Khách đặt",
            CustomerPhone = "0900000000",
            GuestCount = 2,
            TargetTime = _now,
            Status = ReservationStatus.Booked,
            CreatedByStaff = staff,
            CreatedAt = _now,
            UpdatedAt = _now,
            ReservationTables =
            [
                new ReservationTable { Table = table, CreatedAt = _now }
            ]
        };
        _context.AddRange(role, staff, counter, area, table, reservation);
        await _context.SaveChangesAsync();
        _tableId = table.Id;
        _reservationId = reservation.Id;
    }

    private async Task<Ticket> SeedTicketAsync()
    {
        Counter counter = await _context.Counters.SingleAsync();
        Area area = await _context.Areas.SingleAsync();
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.Shifts.Add(shift);
        await _context.SaveChangesAsync();
        int staffId = await _context.StaffAccounts.Select(x => x.Id).SingleAsync();
        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = staffId,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0m,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();
        var ticket = new Ticket
        {
            Code = "T-STATUS-1",
            TableId = _tableId,
            AreaId = area.Id,
            CounterId = counter.Id,
            CashDrawerSessionId = drawer.Id,
            ShiftId = shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        return ticket;
    }

    private async Task<(string Status, DateTime UpdatedAt)> TableStateAsync() => await _context.Tables
        .AsNoTracking()
        .Where(x => x.Id == _tableId)
        .Select(x => new ValueTuple<string, DateTime>(x.Status, x.UpdatedAt))
        .SingleAsync();
}
