using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Behaviors;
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
using SetT = Rpom.Application.Cashier.SetTicketTables.SetTicketTables;

namespace Rpom.Application.Tests.Cashier;

public sealed class SetTicketTablesTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;
    private int _tableA;
    private int _tableB;
    private int _tableC;
    private int _otherAreaTable;
    private int _otherAreaTable2;
    private int _crossCounterTable;
    private int _inactiveTable;
    private int _itemId;
    private int _uomId;
    private long _ticketId;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _database.GetConnectionString(),
                npgsql => npgsql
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
    public async Task Restaurant_SetTables_AddsAndRemovesInOneAtomicSave()
    {
        Result<SetT.Response> result = await Handle(
            _tableA,
            [_tableA, _tableC],
            TicketTableMode.Restaurant);

        result.IsSuccess.Should().BeTrue();
        (await AssignmentsAsync()).Should().Equal(
            (_tableA, true),
            (_tableC, false));
        (await TableStatusAsync(_tableB)).Should().Be(TableStatus.Available);
        (await TableStatusAsync(_tableC)).Should().Be(TableStatus.Occupied);
    }

    [Fact]
    public async Task Restaurant_SetTables_RejectsQuickServiceWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(
            _tableA,
            [_tableA, _tableC],
            TicketTableMode.QuickService);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.RestaurantModeRequired");
        (await AssignmentsAsync()).Should().Equal(
            (_tableA, true),
            (_tableB, false));
        (await TableStatusAsync(_tableB)).Should().Be(TableStatus.Occupied);
        (await TableStatusAsync(_tableC)).Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task EmptySet_RejectsWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(_tableA, [], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("TicketTable.EmptySet");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task DuplicateTableIds_RejectsWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(
            _tableA, [_tableA, _tableA], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("TicketTable.DuplicateTable");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task PrimaryOutsideSet_RejectsWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(
            _tableA, [_tableB], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("TicketTable.PrimaryNotInSet");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task MixedAreaSet_RejectsWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(
            _tableA, [_tableA, _otherAreaTable], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("TicketTable.DifferentArea");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task DifferentAreaSingleTableReplacement_IsAllowed()
    {
        Result<SetT.Response> result = await Handle(
            _otherAreaTable, [_otherAreaTable], TicketTableMode.Restaurant);

        result.IsSuccess.Should().BeTrue();
        (await TicketAsync()).AreaId.Should().Be(await AreaIdAsync(_otherAreaTable));
        (await AssignmentsAsync()).Should().Equal((_otherAreaTable, true));
    }

    [Fact]
    public async Task CrossCounterSet_RejectsWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(
            _crossCounterTable, [_crossCounterTable], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("TicketTable.CrossCounter");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task InactiveTable_RejectsWithoutMutation()
    {
        Result<SetT.Response> result = await Handle(
            _inactiveTable, [_inactiveTable], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("Table.NotFound");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task UnrelatedOwner_RejectsWithoutMutation()
    {
        await SeedOtherOwnerAsync(_tableC);

        Result<SetT.Response> result = await Handle(
            _tableA, [_tableA, _tableC], TicketTableMode.Restaurant);

        result.Error.Code.Should().Be("TicketTable.TargetOccupied");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task ReservationHeldAddedTable_RejectsWithoutMutation()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                _tableC, null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Rpom.Domain.Reservation.ReservationErrors.TableHeld));

        Result<SetT.Response> result = await Handle(
            _tableA, [_tableA, _tableC], TicketTableMode.Restaurant, holdGuard: hold);

        result.Error.Code.Should().Be("Reservation.TableHeld");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task Pipeline_RollsBackOperationLocks_WhenPostGuardHoldValidationFails()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                _tableC, null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Rpom.Domain.Reservation.ReservationErrors.TableHeld));
        var command = new SetT.Command(_ticketId, _tableA, [_tableA, _tableC]);
        var pipeline = new TransactionPipelineBehavior<SetT.Command, Result<SetT.Response>>(_context);

        Result<SetT.Response> result = await pipeline.Handle(
            command,
            () => Handle(
                _tableA,
                [_tableA, _tableC],
                TicketTableMode.Restaurant,
                holdGuard: hold,
                operationGuard: RealOperationGuard()),
            CancellationToken.None);

        result.Error.Code.Should().Be("Reservation.TableHeld");
        _context.ChangeTracker.Clear();
        (await _context.TableLocks.AnyAsync(row =>
            row.TableId == _tableA || row.TableId == _tableC)).Should().BeFalse();
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task RetainedReservationHeldTable_IsGrandfathered()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                Arg.Any<int>(), null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Rpom.Domain.Reservation.ReservationErrors.TableHeld));

        Result<SetT.Response> result = await Handle(
            _tableA, [_tableA, _tableB], TicketTableMode.Restaurant, holdGuard: hold);

        result.IsSuccess.Should().BeTrue();
        await hold.DidNotReceiveWithAnyArgs()
            .EnsureOwnershipIncreaseAllowedAsync(default, default, default);
    }

    [Fact]
    public async Task LiveOperationLockOnAddedTable_RejectsWithoutMutation()
    {
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<int>(0) == _tableC
                ? Result.Failure(TableLockErrors.HeldByOther("Nhân viên X"))
                : Result.Success());

        Result<SetT.Response> result = await Handle(
            _tableA, [_tableA, _tableC], TicketTableMode.Restaurant, operationGuard: guard);

        result.Error.Code.Should().Be("TableLock.HeldByOther");
        await AssertOriginalAssignmentsAsync();
    }

    [Fact]
    public async Task OperationGuard_UsesAscendingPrimaryAndAddedTableOrder()
    {
        var calls = new List<int>();
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                calls.Add(call.ArgAt<int>(0));
                return Result.Success();
            });

        Result<SetT.Response> result = await Handle(
            _tableA, [_tableC, _tableA], TicketTableMode.Restaurant, operationGuard: guard);

        result.IsSuccess.Should().BeTrue();
        calls.Should().Equal(new[] { _tableA, _tableC }.Order());
    }

    [Fact]
    public async Task AssignmentChangedInsideRowLock_RejectsStaleLockSet()
    {
        Result<SetT.Response> result = await Handle(
            _tableA,
            [_tableA, _tableB],
            TicketTableMode.Restaurant,
            rowLock: new CallbackRowLockService(SimulateAssignmentChangeAsync));

        result.Error.Code.Should().Be("Ticket.TableOwnershipChanged");
    }

    [Fact]
    public async Task CrossAreaReplacement_ReleasesOldSetAndRunsTransferEffectsOnce()
    {
        await SeedDraftCartAsync();
        var recompute = Substitute.For<ITicketRecomputeService>();

        Result<SetT.Response> result = await Handle(
            _otherAreaTable,
            [_otherAreaTable, _otherAreaTable2],
            TicketTableMode.Restaurant,
            recompute: recompute);

        result.IsSuccess.Should().BeTrue();
        result.Value.ClearedCartItemCount.Should().Be(1);
        Ticket ticket = await TicketAsync();
        ticket.AreaId.Should().Be(await AreaIdAsync(_otherAreaTable));
        ticket.ServiceChargePercent.Should().Be(10m);
        (await AssignmentsAsync()).Should().Equal(
            (_otherAreaTable, true),
            (_otherAreaTable2, false));
        (await _context.CartItems.CountAsync()).Should().Be(0);
        (await _context.AuditLogs.CountAsync(row =>
            row.EntityType == nameof(Ticket) && row.EntityId == _ticketId && row.Action == "SET_TICKET_TABLES"))
            .Should().Be(1);
        await recompute.Received(1).RecomputeAsync(_ticketId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PrimaryChange_WhenGuardAddedOldLock_LeavesOnlyNewPrimaryLock()
    {
        Ticket before = await TicketAsync();
        var recompute = Substitute.For<ITicketRecomputeService>();
        Result<SetT.Response> result = await Handle(
            _tableB,
            [_tableB, _tableC],
            TicketTableMode.Restaurant,
            operationGuard: RealOperationGuard(),
            recompute: recompute);

        result.IsSuccess.Should().BeTrue();
        (await CurrentStaffLockTableIdsAsync()).Should().Equal(_tableB);
        Ticket after = await TicketAsync();
        after.AreaId.Should().Be(before.AreaId);
        after.ServiceChargePercent.Should().Be(before.ServiceChargePercent);
        after.TotalAmount.Should().Be(before.TotalAmount);
        await recompute.DidNotReceiveWithAnyArgs().RecomputeAsync(default, default);
    }

    [Fact]
    public async Task ExistingSecondary_CanBePromotedRepeatedly_WithoutViolatingPrimaryConstraint()
    {
        for (int cycle = 0; cycle < 3; cycle++)
        {
            Result<SetT.Response> promoteB = await Handle(
                _tableB,
                [_tableA, _tableB],
                TicketTableMode.Restaurant);

            promoteB.IsSuccess.Should().BeTrue();
            (await AssignmentsAsync()).Should().Equal(
                (_tableA, false),
                (_tableB, true));
            _context.ChangeTracker.Clear();

            Result<SetT.Response> promoteA = await Handle(
                _tableA,
                [_tableA, _tableB],
                TicketTableMode.Restaurant);

            promoteA.IsSuccess.Should().BeTrue();
            (await AssignmentsAsync()).Should().Equal(
                (_tableA, true),
                (_tableB, false));
            _context.ChangeTracker.Clear();
        }
    }

    [Fact]
    public async Task AddedSecondaryTemporaryLock_IsRemovedWhenPrimaryStaysTheSame()
    {
        Result<SetT.Response> result = await Handle(
            _tableA,
            [_tableA, _tableB, _tableC],
            TicketTableMode.Restaurant,
            operationGuard: RealOperationGuard());

        result.IsSuccess.Should().BeTrue();
        (await CurrentStaffLockTableIdsAsync()).Should().Equal(_tableA);
    }

    [Fact]
    public async Task RetainedSecondaryLiveOtherStaffLock_RejectsWithoutMutation()
    {
        await SeedOtherStaffLockAsync(_tableB);

        Result<SetT.Response> result = await Handle(
            _tableA,
            [_tableA, _tableB],
            TicketTableMode.Restaurant,
            operationGuard: RealOperationGuard());

        result.Error.Code.Should().Be("TableLock.HeldByOther");
        await AssertOriginalAssignmentsAsync();
        (await _context.AuditLogs.CountAsync(row =>
            row.EntityType == nameof(Ticket) && row.EntityId == _ticketId && row.Action == "SET_TICKET_TABLES"))
            .Should().Be(0);
        (await _context.TableLocks.AnyAsync(row =>
            row.TableId == _tableB && row.StaffAccountId != _staffId)).Should().BeTrue();
    }

    private Task<Result<SetT.Response>> Handle(
        int primaryTableId,
        IReadOnlyList<int> tableIds,
        TicketTableMode mode,
        IReservationHoldGuard? holdGuard = null,
        ITableOperationGuard? operationGuard = null,
        ITableRowLockService? rowLock = null,
        ITicketRecomputeService? recompute = null,
        IConfigValueService? config = null)
    {
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(_staffId);

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        if (operationGuard is null)
        {
            operationGuard = Substitute.For<ITableOperationGuard>();
            operationGuard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(Result.Success());
        }

        var modeService = Substitute.For<ITicketTableModeService>();
        modeService.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);

        return new SetT.Handler(
                _context,
                currentStaff,
                clock,
                operationGuard,
                modeService,
                rowLock ?? new PostgresTableRowLockService(_context),
                holdGuard ?? TicketTableTestDoubles.AllowHold(),
                Substitute.For<IVersionService>(),
                recompute ?? Substitute.For<ITicketRecomputeService>(),
                config ?? Config())
            .Handle(new SetT.Command(_ticketId, primaryTableId, tableIds), CancellationToken.None);
    }

    private async Task SeedAsync()
    {
        var role = new Role
        {
            Code = "CASHIER",
            Name = "Cashier",
            IsSystemRole = true,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var staff = new StaffAccount
        {
            Username = "cashier",
            PasswordHash = "hash",
            FullName = "Thu ngân",
            Role = role,
            IsActive = true,
            IsLocked = false,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var counter = new Counter
        {
            Name = "Q1",
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var area = new Area
        {
            Counter = counter,
            Name = "Khu A",
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var otherArea = new Area
        {
            Counter = counter,
            Name = "Khu B",
            ServiceChargePercent = 10m,
            ServiceChargeVatPercent = 8m,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var otherCounter = new Counter
        {
            Name = "Q2",
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var crossCounterArea = new Area
        {
            Counter = otherCounter,
            Name = "Khu C",
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var tableA = NewTable(area, "A01", TableStatus.Occupied);
        var tableB = NewTable(area, "A02", TableStatus.Occupied);
        var tableC = NewTable(area, "A03", TableStatus.Available);
        var otherAreaTable = NewTable(otherArea, "B01", TableStatus.Available);
        var otherAreaTable2 = NewTable(otherArea, "B02", TableStatus.Available);
        var crossCounterTable = NewTable(crossCounterArea, "C01", TableStatus.Available);
        var inactiveTable = NewTable(area, "A99", TableStatus.Available);
        inactiveTable.IsActive = false;
        var uom = new Uom
        {
            Code = "phan",
            Name = "Phần",
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var item = new Item
        {
            Code = "PHO",
            Name = "Phở",
            BaseUom = uom,
            VatPercent = 8m,
            IsStockable = false,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var shift = new Shift
        {
            Code = "S1",
            Name = "Sáng",
            BeginTime = new TimeOnly(0, 0),
            EndTime = new TimeOnly(23, 59),
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.AddRange(
            role, staff, counter, otherCounter, area, otherArea, crossCounterArea,
            tableA, tableB, tableC, otherAreaTable, otherAreaTable2, crossCounterTable,
            inactiveTable, shift, uom, item);
        await _context.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = "T-SET-1",
            TableId = tableA.Id,
            AreaId = area.Id,
            CounterId = counter.Id,
            CashDrawerSessionId = drawer.Id,
            ShiftId = shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 4,
            Subtotal = 200_000,
            TotalAmount = 216_000,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.AddRange(
            new TicketTableAssignment
            {
                TicketId = ticket.Id,
                TableId = tableA.Id,
                IsPrimary = true,
                AssignedAt = _now
            },
            new TicketTableAssignment
            {
                TicketId = ticket.Id,
                TableId = tableB.Id,
                IsPrimary = false,
                AssignedAt = _now
            });
        await _context.SaveChangesAsync();

        _staffId = staff.Id;
        _tableA = tableA.Id;
        _tableB = tableB.Id;
        _tableC = tableC.Id;
        _otherAreaTable = otherAreaTable.Id;
        _otherAreaTable2 = otherAreaTable2.Id;
        _crossCounterTable = crossCounterTable.Id;
        _inactiveTable = inactiveTable.Id;
        _itemId = item.Id;
        _uomId = uom.Id;
        _ticketId = ticket.Id;
        _context.ChangeTracker.Clear();
    }

    private Table NewTable(Area area, string code, string status) => new()
    {
        Area = area,
        Code = code,
        SeatCount = 4,
        Status = status,
        IsActive = true,
        CreatedAt = _now,
        UpdatedAt = _now
    };

    private async Task<List<(int TableId, bool IsPrimary)>> AssignmentsAsync() =>
        await _context.TicketTableAssignments
            .AsNoTracking()
            .Where(row => row.TicketId == _ticketId)
            .OrderBy(row => row.TableId)
            .Select(row => new ValueTuple<int, bool>(row.TableId, row.IsPrimary))
            .ToListAsync();

    private async Task<string> TableStatusAsync(int tableId) =>
        await _context.Tables
            .AsNoTracking()
            .Where(row => row.Id == tableId)
            .Select(row => row.Status)
            .SingleAsync();

    private async Task<Ticket> TicketAsync() =>
        await _context.Tickets.AsNoTracking().SingleAsync(row => row.Id == _ticketId);

    private async Task<int> AreaIdAsync(int tableId) =>
        await _context.Tables.AsNoTracking()
            .Where(row => row.Id == tableId)
            .Select(row => row.AreaId)
            .SingleAsync();

    private async Task<int[]> CurrentStaffLockTableIdsAsync() =>
        await _context.TableLocks.AsNoTracking()
            .Where(row => row.StaffAccountId == _staffId)
            .OrderBy(row => row.TableId)
            .Select(row => row.TableId)
            .ToArrayAsync();

    private async Task AssertOriginalAssignmentsAsync() =>
        (await AssignmentsAsync()).Should().Equal(
            (_tableA, true),
            (_tableB, false));

    private async Task SeedOtherOwnerAsync(int tableId)
    {
        Ticket source = await _context.Tickets.AsNoTracking().SingleAsync(row => row.Id == _ticketId);
        var other = new Ticket
        {
            Code = "T-OTHER",
            TableId = tableId,
            AreaId = source.AreaId,
            CounterId = source.CounterId,
            CashDrawerSessionId = source.CashDrawerSessionId,
            ShiftId = source.ShiftId,
            Status = TicketStatus.Open,
            GuestCount = 1,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.Tickets.Add(other);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = other.Id,
            TableId = tableId,
            IsPrimary = true,
            AssignedAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private async Task SimulateAssignmentChangeAsync()
    {
        TicketTableAssignment secondary = await _context.TicketTableAssignments.SingleAsync(row =>
            row.TicketId == _ticketId && row.TableId == _tableB);
        _context.TicketTableAssignments.Remove(secondary);
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = _ticketId,
            TableId = _tableC,
            IsPrimary = false,
            AssignedAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private async Task SeedDraftCartAsync()
    {
        var order = new Order
        {
            TicketId = _ticketId,
            OrderNumber = 1,
            Status = OrderStatus.Draft,
            CreatedByStaffId = _staffId,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();
        _context.CartItems.Add(new CartItem
        {
            OrderId = order.Id,
            ItemId = _itemId,
            ItemCode = "PHO",
            ItemName = "Phở",
            UomId = _uomId,
            UomCode = "phan",
            UomName = "Phần",
            Quantity = 1,
            UnitPrice = 50_000m,
            VatPercent = 8m,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 8m,
            LineSubtotal = 50_000m,
            LineTotal = 56_700m,
            CreatedAt = _now,
            UpdatedAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private async Task SeedOtherStaffLockAsync(int tableId)
    {
        Role role = await _context.Roles.SingleAsync();
        var staff = new StaffAccount
        {
            Username = "other-staff",
            PasswordHash = "hash",
            FullName = "Nhân viên khác",
            RoleId = role.Id,
            IsActive = true,
            IsLocked = false,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.StaffAccounts.Add(staff);
        await _context.SaveChangesAsync();
        _context.TableLocks.Add(new TableLock
        {
            TableId = tableId,
            StaffAccountId = staff.Id,
            StaffName = staff.FullName,
            AcquiredAt = _now,
            LastHeartbeatAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
    }

    private TableOperationGuard RealOperationGuard() => new(_context, Clock(), Config());

    private IDateTimeProvider Clock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        return clock;
    }

    private static IConfigValueService Config()
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.ArgAt<string>(0) switch
            {
                Rpom.Application.Configuration.ConfigCodes.TableLockTtlSeconds => "60",
                Rpom.Application.Configuration.ConfigCodes.TransferUseTargetAreaServiceCharge => "true",
                _ => null
            });
        return config;
    }

    private sealed class CallbackRowLockService(Func<Task> callback) : ITableRowLockService
    {
        public Task LockAsync(IEnumerable<int> tableIds, CancellationToken ct) => callback();
    }
}
