using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.AcquireTableLock;
using Rpom.Application.Reservation.CreateReservation;
using Rpom.Application.Reservation.SeatReservation;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Rpom.Application.Tests.Cashier;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Reservation;

/// <summary>UC-R3 — SeatReservation: opens per-table tickets and marks reservation ARRIVED.</summary>
public sealed class SeatReservationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private DbContextOptions<ApplicationDbContext> _options = null!;

    // counter1 + its tables (counter1 has an open cash drawer)
    private int _staffId, _counter1, _tableA, _tableB, _tableD;

    // counter2 + its table (counter2 has NO cash drawer — used for NoOpenCashDrawer test)
    private int _counter2, _tableC;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(_options);
        await _ctx.Database.MigrateAsync();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    // ---------- existing tests (untouched) ----------

    [Fact]
    public async Task Seat_OpensOneTicketPerSelectedTable_AndMarksArrived()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA, _tableB });
        await Lock(_tableA); await Lock(_tableB);

        var res = await Seat().Handle(new SeatReservation.Command(rid, null, new[]
        {
            new SeatReservation.SeatTable(_tableA, 3),
            new SeatReservation.SeatTable(_tableB, 3)
        }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Tickets.Should().HaveCount(2);
        (await _ctx.Reservations.AsNoTracking().FirstAsync(x => x.Id == rid)).Status
            .Should().Be(ReservationStatus.Arrived);
        (await _ctx.Tickets.CountAsync(t => t.ReservationId == rid)).Should().Be(2);
        var assignments = await _ctx.TicketTableAssignments.AsNoTracking()
            .Where(x => x.Ticket.ReservationId == rid).ToListAsync();
        assignments.Should().HaveCount(2);
        assignments.Should().OnlyContain(x => x.IsPrimary);
        (await _ctx.Tables.Where(t => t.Id == _tableA).Select(t => t.Status).FirstAsync())
            .Should().Be(TableStatus.Occupied);
    }

    [Fact]
    public async Task Seat_PastWindow_Fails()
    {
        long rid = await CreateBooking(DateTime.UtcNow.AddDays(-1), new[] { _tableA });
        await Lock(_tableA);
        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);
        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.WindowExpired");
    }

    // ---------- new tests ----------

    /// <summary>
    ///     D5/D6 flexibility rule: the handler seats the ACTUAL presented table, which may differ
    ///     from the booked table. The ticket links to the actual table, not the booked one.
    /// </summary>
    [Fact]
    public async Task Seat_OnDifferentTableThanBooked_LinksActualSeatedTable()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });
        await Lock(_tableD);

        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableD, 2) }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Tickets.Should().HaveCount(1);
        res.Value.Tickets[0].TableId.Should().Be(_tableD);
        (await _ctx.Tickets.Where(t => t.ReservationId == rid).Select(t => t.TableId).FirstAsync())
            .Should().Be(_tableD);
        (await _ctx.Reservations.AsNoTracking().FirstAsync(r => r.Id == rid)).Status
            .Should().Be(ReservationStatus.Arrived);
        (await _ctx.Tables.Where(t => t.Id == _tableD).Select(t => t.Status).FirstAsync())
            .Should().Be(TableStatus.Occupied);
    }

    /// <summary>
    ///     Seating a subset of the booked tables is allowed; only selected tables get tickets
    ///     and the non-selected booked table stays Available.
    /// </summary>
    [Fact]
    public async Task Seat_SubsetOfBookedTables_OpensOnlySelected()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA, _tableB });
        await Lock(_tableA);

        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Tickets.Should().HaveCount(1);
        res.Value.Tickets[0].TableId.Should().Be(_tableA);
        (await _ctx.Reservations.AsNoTracking().FirstAsync(r => r.Id == rid)).Status
            .Should().Be(ReservationStatus.Arrived);
        (await _ctx.Tables.Where(t => t.Id == _tableB).Select(t => t.Status).FirstAsync())
            .Should().Be(TableStatus.Available);
    }

    /// <summary>
    ///     Seating without acquiring the operation lock first is rejected (BR-lock).
    /// </summary>
    [Fact]
    public async Task Seat_TableNotLocked_AcquiresIt()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });
        // intentionally do NOT call Lock(_tableA)

        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);

        // Nobody holds the table, so seating takes the lock on the way through rather
        // than making the caller acquire it first.
        res.IsSuccess.Should().BeTrue();
        (await _ctx.TableLocks.AnyAsync(l => l.TableId == _tableA)).Should().BeTrue();
    }

    /// <summary>
    ///     The actual table may be in another counter. Drawer, shift, area and service charge
    ///     come from the actual table while the reservation's planned counter remains unchanged.
    /// </summary>
    [Fact]
    public async Task Seat_CrossCounter_UsesActualCounterOperationalContext()
    {
        // Reservation is on counter1; tableC is on counter2.
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });
        long drawerId = await OpenDrawer(_counter2);
        await Lock(_tableC);

        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableC, 2) }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        Ticket ticket = await _ctx.Tickets.AsNoTracking().SingleAsync(t => t.ReservationId == rid);
        var actual = await _ctx.Tables.AsNoTracking()
            .Where(t => t.Id == _tableC)
            .Select(t => new { t.AreaId, t.Area.ServiceChargeVatPercent })
            .SingleAsync();
        CashDrawerSession drawer = await _ctx.CashDrawerSessions.AsNoTracking()
            .SingleAsync(d => d.Id == drawerId);
        ticket.AreaId.Should().Be(actual.AreaId);
        ticket.CounterId.Should().Be(_counter2);
        ticket.CashDrawerSessionId.Should().Be(drawerId);
        ticket.ShiftId.Should().Be(drawer.ShiftId);
        ticket.ServiceChargePercent.Should().Be(9m);
        ticket.ServiceChargeVatPercent.Should().Be(actual.ServiceChargeVatPercent);
        (await _ctx.Reservations.AsNoTracking().SingleAsync(r => r.Id == rid)).CounterId
            .Should().Be(_counter1);
        (await _ctx.ReservationTables.AsNoTracking().Where(x => x.ReservationId == rid)
            .Select(x => x.TableId).ToListAsync()).Should().Equal(_tableA);
    }

    /// <summary>
    ///     Seating a non-existent reservation id is rejected immediately.
    /// </summary>
    [Fact]
    public async Task Seat_NotFound_Fails()
    {
        // No lock needed — handler checks reservation existence first.
        var res = await Seat().Handle(new SeatReservation.Command(999999L, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.NotFound");
    }

    /// <summary>
    ///     A second seat attempt on the same reservation fails because it is now ARRIVED.
    /// </summary>
    [Fact]
    public async Task Seat_AlreadyArrived_Fails()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });

        await Lock(_tableA);
        var first = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);
        first.IsSuccess.Should().BeTrue("first seat should succeed");

        // Lock is still valid (same staff); re-acquire heartbeat before second attempt.
        await Lock(_tableA);
        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.NotBooked");
    }

    /// <summary>
    ///     A cancelled reservation cannot be seated (status != BOOKED).
    /// </summary>
    [Fact]
    public async Task Seat_Cancelled_Fails()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });

        // Force the reservation into Cancelled state directly.
        var reservation = await _ctx.Reservations.FirstAsync(r => r.Id == rid);
        reservation.Status = ReservationStatus.Cancelled;
        reservation.UpdatedAt = DateTime.UtcNow;
        await _ctx.SaveChangesAsync();

        await Lock(_tableA);

        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.NotBooked");
    }

    /// <summary>
    ///     When the reservation's counter has no open cash drawer, seating is rejected.
    /// </summary>
    [Fact]
    public async Task Seat_NoOpenCashDrawer_Fails()
    {
        // Reservation on counter2 (tableC) — counter2 has no drawer.
        long rid = await CreateBookingOnCounter(_counter2, DateTime.UtcNow, new[] { _tableC });
        await Lock(_tableC);

        var res = await Seat().Handle(new SeatReservation.Command(rid, null,
            new[] { new SeatReservation.SeatTable(_tableC, 2) }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Ticket.NoOpenCashDrawer");
    }

    [Fact]
    public async Task Seat_RestaurantMode_OpensOneTicketWithExplicitPrimaryAndSecondaries()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA, _tableB });

        var res = await Seat(TicketTableMode.Restaurant).Handle(
            new SeatReservation.Command(rid, _tableB, new[]
            {
                new SeatReservation.SeatTable(_tableA, 2),
                new SeatReservation.SeatTable(_tableB, 4)
            }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Tickets.Should().ContainSingle();
        Ticket ticket = await _ctx.Tickets.AsNoTracking().SingleAsync(t => t.ReservationId == rid);
        ticket.TableId.Should().Be(_tableB);
        ticket.GuestCount.Should().Be(6);
        var assignments = await _ctx.TicketTableAssignments.AsNoTracking()
            .Where(x => x.TicketId == ticket.Id).OrderBy(x => x.TableId).ToListAsync();
        assignments.Should().HaveCount(2);
        assignments.Single(x => x.IsPrimary).TableId.Should().Be(_tableB);
    }

    [Fact]
    public async Task Seat_RestaurantMode_PrimaryMustBeSelected()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA, _tableB });

        var res = await Seat(TicketTableMode.Restaurant).Handle(
            new SeatReservation.Command(rid, _tableD,
                new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.PrimaryTableInvalid");
    }

    [Fact]
    public async Task Seat_ActualTablesAcrossAreas_Fails()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });

        var res = await Seat().Handle(new SeatReservation.Command(rid, null, new[]
        {
            new SeatReservation.SeatTable(_tableA, 2),
            new SeatReservation.SeatTable(_tableC, 2)
        }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.SeatTablesCrossArea");
    }

    [Fact]
    public async Task Seat_TableHeldByAnotherReservation_Fails()
    {
        long arrivingReservationId = await CreateBooking(DateTime.UtcNow, new[] { _tableA });
        await CreateBooking(DateTime.UtcNow, new[] { _tableD });

        var res = await Seat().Handle(new SeatReservation.Command(arrivingReservationId, null,
            new[] { new SeatReservation.SeatTable(_tableD, 2) }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.TableHeld");
        (await _ctx.Tickets.AnyAsync(t => t.ReservationId == arrivingReservationId)).Should().BeFalse();
    }

    [Fact]
    public async Task Seat_ConcurrentOwnershipCommittedWhileWaiting_FailsAtomically()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA });
        await using var winner = new ApplicationDbContext(_options);
        await using var contender = new ApplicationDbContext(_options);
        await using var winnerTransaction = await winner.Database.BeginTransactionAsync();

        await new PostgresTableRowLockService(winner).LockAsync([_tableA], CancellationToken.None);
        Task<Rpom.Domain.Common.Result<SeatReservation.Response>> blocked = Seat(contender).Handle(
            new SeatReservation.Command(rid, null,
                new[] { new SeatReservation.SeatTable(_tableA, 2) }), CancellationToken.None);
        (await Task.WhenAny(blocked, Task.Delay(300))).Should().NotBe(blocked);

        var table = await winner.Tables.AsNoTracking().Where(t => t.Id == _tableA)
            .Select(t => new
            {
                t.AreaId,
                t.Area.CounterId,
                t.Area.ServiceChargePercent,
                t.Area.ServiceChargeVatPercent
            }).SingleAsync();
        var drawer = await winner.CashDrawerSessions.AsNoTracking()
            .Where(d => d.CounterId == table.CounterId && d.Status == CashDrawerStatus.Open)
            .Select(d => new { d.Id, d.ShiftId }).SingleAsync();
        DateTime now = DateTime.UtcNow;
        var competingTicket = new Ticket
        {
            Code = $"TK-RACE-{now:HHmmssfff}",
            TableId = _tableA,
            AreaId = table.AreaId,
            CounterId = table.CounterId,
            CashDrawerSessionId = drawer.Id,
            ShiftId = drawer.ShiftId,
            GuestCount = 1,
            WaiterStaffId = _staffId,
            Status = TicketStatus.Open,
            OpenedAt = now,
            ServiceChargePercent = table.ServiceChargePercent,
            ServiceChargeVatPercent = table.ServiceChargeVatPercent,
            CreatedAt = now,
            UpdatedAt = now
        };
        winner.Tickets.Add(competingTicket);
        await winner.SaveChangesAsync();
        winner.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = competingTicket.Id,
            TableId = _tableA,
            IsPrimary = true,
            AssignedAt = now
        });
        await winner.SaveChangesAsync();
        await winnerTransaction.CommitAsync();

        var result = await blocked.WaitAsync(TimeSpan.FromSeconds(5));
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.SeatTableOccupied");

        (await _ctx.Tickets.AsNoTracking().AnyAsync(t => t.ReservationId == rid)).Should().BeFalse();
    }

    [Fact]
    public async Task Seat_ConcurrentDisjointTables_ForSameReservation_OnlyOneCheckInSucceeds()
    {
        long rid = await CreateBooking(DateTime.UtcNow, new[] { _tableA, _tableB });
        await using var firstContext = new ApplicationDbContext(_options);
        await using var secondContext = new ApplicationDbContext(_options);
        await using var firstTransaction = await firstContext.Database.BeginTransactionAsync();
        await using var secondTransaction = await secondContext.Database.BeginTransactionAsync();

        Task<Rpom.Domain.Common.Result<SeatReservation.Response>> firstRequest = Seat(firstContext).Handle(
            new SeatReservation.Command(rid, null,
                new[] { new SeatReservation.SeatTable(_tableA, 3) }), CancellationToken.None);
        Task<Rpom.Domain.Common.Result<SeatReservation.Response>> secondRequest = Seat(secondContext).Handle(
            new SeatReservation.Command(rid, null,
                new[] { new SeatReservation.SeatTable(_tableB, 3) }), CancellationToken.None);

        Task<Rpom.Domain.Common.Result<SeatReservation.Response>> winnerTask =
            await Task.WhenAny(firstRequest, secondRequest).WaitAsync(TimeSpan.FromSeconds(5));
        Rpom.Domain.Common.Result<SeatReservation.Response> winner = await winnerTask;
        winner.IsSuccess.Should().BeTrue();
        if (ReferenceEquals(winnerTask, firstRequest))
        {
            await firstTransaction.CommitAsync();
        }
        else
        {
            await secondTransaction.CommitAsync();
        }

        Task<Rpom.Domain.Common.Result<SeatReservation.Response>> loserTask =
            ReferenceEquals(winnerTask, firstRequest) ? secondRequest : firstRequest;
        Rpom.Domain.Common.Result<SeatReservation.Response> loser =
            await loserTask.WaitAsync(TimeSpan.FromSeconds(5));
        if (ReferenceEquals(loserTask, firstRequest))
        {
            if (loser.IsSuccess) await firstTransaction.CommitAsync();
            else await firstTransaction.RollbackAsync();
        }
        else
        {
            if (loser.IsSuccess) await secondTransaction.CommitAsync();
            else await secondTransaction.RollbackAsync();
        }

        loser.IsFailure.Should().BeTrue();
        loser.Error.Code.Should().Be("Reservation.NotBooked");
        await using var verification = new ApplicationDbContext(_options);
        (await verification.Tickets.AsNoTracking().CountAsync(t => t.ReservationId == rid)).Should().Be(1);
        (await verification.Reservations.AsNoTracking().SingleAsync(r => r.Id == rid)).Status
            .Should().Be(ReservationStatus.Arrived);
    }

    // ---------- helpers ----------

    private SeatReservation.Handler Seat(TicketTableMode mode = TicketTableMode.QuickService) =>
        Seat(_ctx, mode);

    private SeatReservation.Handler Seat(
        ApplicationDbContext context,
        TicketTableMode mode = TicketTableMode.QuickService) =>
        new(context, Staff(), Clock(), new TableOperationGuard(context, Clock(), Config()), Config(),
            Version(), ModeService(mode), new PostgresTableRowLockService(context),
            new ReservationHoldGuard(context, Clock(), Config()));
    private static ITicketTableModeService ModeService(TicketTableMode mode)
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);
        return service;
    }

    private async Task Lock(int tableId) =>
        await new AcquireTableLock.Handler(_ctx, Staff(), Clock(), Version(), Config(),
                TicketTableTestDoubles.QuickServiceMode(),
                new TableOperationGuard(_ctx, Clock(), Config()))
            .Handle(new AcquireTableLock.Command(tableId), CancellationToken.None);

    private async Task<long> CreateBooking(DateTime target, int[] tableIds) =>
        (await new CreateReservation.Handler(_ctx, Staff(), Clock(), Config(), Version())
            .Handle(new CreateReservation.Command(
                _counter1, target, "Long", "0901", 6, null, tableIds), CancellationToken.None)).Value.ReservationId;

    private async Task<long> CreateBookingOnCounter(int counterId, DateTime target, int[] tableIds) =>
        (await new CreateReservation.Handler(_ctx, Staff(), Clock(), Config(), Version())
            .Handle(new CreateReservation.Command(
                counterId, target, "Long", "0901", 6, null, tableIds), CancellationToken.None)).Value.ReservationId;

    private async Task<long> OpenDrawer(int counterId)
    {
        Shift shift = await _ctx.Shifts.FirstAsync();
        var drawer = new CashDrawerSession
        {
            CounterId = counterId,
            OpenedByStaffAccountId = _staffId,
            ShiftId = shift.Id,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0m,
            OpenedAt = DateTime.UtcNow,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();
        return drawer.Id;
    }

    private static IConfigValueService Config()
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        c.GetAsync(Rpom.Application.Configuration.ConfigCodes.ReservationMinAdvanceMinutes, Arg.Any<CancellationToken>()).Returns("0");
        return c;
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }

    private static IVersionService Version() => Substitute.For<IVersionService>();

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngân", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };

        // counter1 — has open cash drawer
        var counter1 = new Counter { Name = "C1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a1 = new Area { Counter = counter1, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now };
        var tA = new Table { Area = a1, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var tB = new Table { Area = a1, Code = "T02", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        // tableD: a second free table on counter1, not pre-booked in any test
        var tD = new Table { Area = a1, Code = "T04", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };

        // counter2 — deliberately has NO cash drawer
        var counter2 = new Counter { Name = "C2", DisplayOrder = 2, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a2 = new Area { Counter = counter2, Name = "B", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 9m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now };
        var tC = new Table { Area = a2, Code = "T03", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var shift = new Shift { Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, counter1, a1, tA, tB, tD, counter2, a2, tC, shift);
        await _ctx.SaveChangesAsync();

        // Open drawer only on counter1.
        var drawer = new CashDrawerSession
        {
            Counter = counter1,
            OpenedByStaffAccountId = staff.Id,
            ShiftId = shift.Id,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0m,
            OpenedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
        _ctx.Add(drawer);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id;
        _counter1 = counter1.Id;
        _tableA = tA.Id;
        _tableB = tB.Id;
        _tableD = tD.Id;
        _counter2 = counter2.Id;
        _tableC = tC.Id;
    }
}
