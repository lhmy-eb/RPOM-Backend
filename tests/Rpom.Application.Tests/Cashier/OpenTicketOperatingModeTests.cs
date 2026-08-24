using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.OpenTicket;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;
using Rpom.Domain.Operations;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;
using ReservationEntity = Rpom.Domain.Reservation.Reservation;

namespace Rpom.Application.Tests.Cashier;

public sealed class OpenTicketOperatingModeTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private DateTime _now;
    private int _staffId;
    private int _counterId;
    private int _tableId;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _database.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;

        _context = new ApplicationDbContext(_options);
        await _context.Database.MigrateAsync();
        _now = DateTime.UtcNow;
        await SeedRestaurantAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task QuickService_AllowsSecondTicketOnSameTable()
    {
        var first = await OpenAsync(TicketTableMode.QuickService);
        var second = await OpenAsync(TicketTableMode.QuickService);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        (await _context.TicketTableAssignments.CountAsync(x => x.TableId == _tableId)).Should().Be(2);
        await AssertPrimaryMirrorAsync(first.Value.TicketId);
        await AssertPrimaryMirrorAsync(second.Value.TicketId);
    }

    [Fact]
    public async Task Restaurant_RejectsSecondOwnerOnSameTable()
    {
        var first = await OpenAsync(TicketTableMode.Restaurant);
        var second = await OpenAsync(TicketTableMode.Restaurant);

        first.IsSuccess.Should().BeTrue();
        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Ticket.TableAlreadyOwned");
        (await _context.TicketTableAssignments.CountAsync(x => x.TableId == _tableId)).Should().Be(1);
        await AssertPrimaryMirrorAsync(first.Value.TicketId);
    }

    [Fact]
    public async Task ActiveReservationHold_RejectsFirstOwnership()
    {
        await SeedActiveHoldAsync();

        var result = await OpenAsync(TicketTableMode.Restaurant);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.TableHeld");
        (await _context.Tickets.CountAsync()).Should().Be(0);
        (await _context.TicketTableAssignments.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task QuickService_ActiveReservationHoldRejectsAdditionalOwnership()
    {
        var first = await OpenAsync(TicketTableMode.QuickService);
        first.IsSuccess.Should().BeTrue();
        await SeedActiveHoldAsync();

        var second = await OpenAsync(TicketTableMode.QuickService);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Reservation.TableHeld");
        (await _context.Tickets.CountAsync()).Should().Be(1);
        (await _context.TicketTableAssignments.CountAsync(x => x.TableId == _tableId)).Should().Be(1);
    }

    [Fact]
    public async Task Restaurant_ConcurrentOpenRequests_SerializeAndOnlyOneOwnsTable()
    {
        await using var winner = new ApplicationDbContext(_options);
        await using var contender = new ApplicationDbContext(_options);
        await using var winnerTransaction = await winner.Database.BeginTransactionAsync();
        await using var contenderTransaction = await contender.Database.BeginTransactionAsync();
        var winnerHasLock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowWinnerToContinue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pausingLock = new PausingRowLockService(
            new PostgresTableRowLockService(winner), winnerHasLock, allowWinnerToContinue.Task);

        Task<Result<OpenTicket.Response>> winningRequest = OpenAsync(
            winner, TicketTableMode.Restaurant, pausingLock);
        await winnerHasLock.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Task<Result<OpenTicket.Response>> losingRequest = OpenAsync(
            contender, TicketTableMode.Restaurant, new PostgresTableRowLockService(contender));
        (await Task.WhenAny(losingRequest, Task.Delay(300))).Should().NotBe(losingRequest);

        allowWinnerToContinue.SetResult();
        Result<OpenTicket.Response> winnerResult = await winningRequest.WaitAsync(TimeSpan.FromSeconds(5));
        await winnerTransaction.CommitAsync();
        Result<OpenTicket.Response> contenderResult = await losingRequest.WaitAsync(TimeSpan.FromSeconds(5));
        await contenderTransaction.RollbackAsync();

        winnerResult.IsSuccess.Should().BeTrue();
        contenderResult.IsFailure.Should().BeTrue();
        contenderResult.Error.Code.Should().Be("Ticket.TableAlreadyOwned");
        await using var verification = new ApplicationDbContext(_options);
        (await verification.TicketTableAssignments.AsNoTracking()
            .CountAsync(x => x.TableId == _tableId)).Should().Be(1);
    }

    private Task<Result<OpenTicket.Response>> OpenAsync(TicketTableMode mode) =>
        OpenAsync(_context, mode, new PostgresTableRowLockService(_context));

    private async Task<Result<OpenTicket.Response>> OpenAsync(
        ApplicationDbContext context,
        TicketTableMode mode,
        ITableRowLockService rowLock)
    {
        var handler = new OpenTicket.Handler(
            context,
            CurrentStaff(),
            Clock(),
            OperationGuard(),
            VersionService(),
            ModeService(mode),
            rowLock,
            HoldGuard(context));
        return await handler.Handle(new OpenTicket.Command(_tableId, 2, null), CancellationToken.None);
    }

    private async Task AssertPrimaryMirrorAsync(long ticketId)
    {
        var ticket = await _context.Tickets.AsNoTracking().SingleAsync(x => x.Id == ticketId);
        var assignments = await _context.TicketTableAssignments
            .AsNoTracking()
            .Where(x => x.TicketId == ticketId)
            .ToListAsync();

        assignments.Should().ContainSingle();
        assignments[0].IsPrimary.Should().BeTrue();
        assignments[0].TableId.Should().Be(ticket.TableId);
    }

    private async Task SeedRestaurantAsync()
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
            Counter = counter,
            Name = "Khu A",
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 8m,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var table = new Table
        {
            Area = area, Code = "A01", SeatCount = 4, Status = TableStatus.Available,
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(role, staff, counter, area, table, shift);
        await _context.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0m,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();
        _staffId = staff.Id;
        _counterId = counter.Id;
        _tableId = table.Id;
        _context.ChangeTracker.Clear();
    }

    private async Task SeedActiveHoldAsync()
    {
        StaffAccount staff = await _context.StaffAccounts.SingleAsync(x => x.Id == _staffId);
        Counter counter = await _context.Counters.SingleAsync(x => x.Id == _counterId);
        Table table = await _context.Tables.SingleAsync(x => x.Id == _tableId);
        var reservation = new ReservationEntity
        {
            Code = $"R-HOLD-{Guid.NewGuid():N}"[..20],
            Counter = counter,
            CustomerName = "Khách đặt",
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

    private IReservationHoldGuard HoldGuard(ApplicationDbContext? context = null)
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.ReservationPreBufferMinutes, Arg.Any<CancellationToken>()).Returns("30");
        config.GetAsync(ConfigCodes.ReservationGracePeriodMinutes, Arg.Any<CancellationToken>()).Returns("30");
        return new ReservationHoldGuard(context ?? _context, Clock(), config);
    }

    private static ITicketTableModeService ModeService(TicketTableMode mode)
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);
        return service;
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

    private static ITableOperationGuard OperationGuard()
    {
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        return guard;
    }

    private static IVersionService VersionService() => Substitute.For<IVersionService>();

    private sealed class PausingRowLockService(
        ITableRowLockService inner,
        TaskCompletionSource winnerHasLock,
        Task allowWinnerToContinue) : ITableRowLockService
    {
        public async Task LockAsync(IEnumerable<int> tableIds, CancellationToken ct)
        {
            await inner.LockAsync(tableIds, ct);
            winnerHasLock.SetResult();
            await allowWinnerToContinue.WaitAsync(ct);
        }
    }
}
