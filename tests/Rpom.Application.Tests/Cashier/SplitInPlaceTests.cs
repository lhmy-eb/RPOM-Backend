using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Cashier;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;
using FloorT = Rpom.Application.Cashier.GetFloorPlan.GetFloorPlan;
using MergeT = Rpom.Application.Cashier.MergeTicket.MergeTicket;
using OnTableT = Rpom.Application.Cashier.GetTicketsOnTable.GetTicketsOnTable;
using OpenT = Rpom.Application.Cashier.OpenTicket.OpenTicket;
using SeatT = Rpom.Application.Reservation.SeatReservation.SeatReservation;
using GuestT = Rpom.Application.Cashier.UpdateTicketGuestCount.UpdateTicketGuestCount;
using SplitT = Rpom.Application.Cashier.SplitTicket.SplitTicket;

namespace Rpom.Application.Tests.Cashier;

public sealed class SplitInPlaceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;
    private int _ownedTable;
    private int _emptyTable;
    private long _ownerTicketId;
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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task SplitInPlace_CreatesUnownedTicketOnSameTable()
    {
        var result = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        long splitId = result.Value.DestinationTicketId;

        Ticket split = await _context.Tickets.AsNoTracking().SingleAsync(t => t.Id == splitId);
        split.TableId.Should().Be(_ownedTable);
        split.SplitFromTicketId.Should().Be(_ownerTicketId);
        split.GuestCount.Should().Be(1);

        (await _context.TicketTableAssignments.AsNoTracking()
            .AnyAsync(a => a.TicketId == splitId)).Should().BeFalse();

        var ownerAssignment = await _context.TicketTableAssignments.AsNoTracking()
            .SingleAsync(a => a.TicketId == _ownerTicketId);
        ownerAssignment.TableId.Should().Be(_ownedTable);
        ownerAssignment.IsPrimary.Should().BeTrue();

        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == _ownerTicketId).Select(t => t.GuestCount).SingleAsync())
            .Should().Be(3);
    }

    [Fact]
    public async Task SplitInPlace_DoesNotConsultReservationHold()
    {
        var hold = Substitute.For<IReservationHoldGuard>();
        hold.EnsureOwnershipIncreaseAllowedAsync(
                Arg.Any<int>(), Arg.Any<long?>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Rpom.Domain.Reservation.ReservationErrors.TableHeld));

        var result = await SplitHandler(hold).Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await hold.DidNotReceiveWithAnyArgs()
            .EnsureOwnershipIncreaseAllowedAsync(default, default, default);
    }

    [Fact]
    public async Task SplitTicket_IsNotAValidSplitSource()
    {
        // Two moved guests so the split ticket can itself pass the guest-count rule and reach the
        // destination-resolution branch, which is what this test is about.
        long splitId = await SplitInPlaceAsync(movedGuests: 2);
        long splitItemId = await _context.OrderItems.AsNoTracking()
            .Where(oi => oi.TicketId == splitId).Select(oi => oi.Id).SingleAsync();

        var result = await SplitHandler().Handle(
            new SplitT.Command(
                splitId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(splitItemId, 1)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.TargetOccupied");
    }

    [Fact]
    public async Task TableStaysOccupied_WhenOnlyASplitTicketRemains()
    {
        long splitId = await SplitInPlaceAsync();

        // Simulate the owner closing: its assignments are removed, then status is refreshed.
        var ownerAssignments = await _context.TicketTableAssignments
            .Where(a => a.TicketId == _ownerTicketId).ToListAsync();
        _context.TicketTableAssignments.RemoveRange(ownerAssignments);
        Ticket owner = await _context.Tickets.SingleAsync(t => t.Id == _ownerTicketId);
        owner.Status = TicketStatus.Closed;
        await _context.SaveChangesAsync();

        await TicketTableStatusSynchronizer.RefreshAsync(
            _context, new[] { _ownedTable }, _now, CancellationToken.None);

        (await _context.Tables.AsNoTracking()
            .Where(t => t.Id == _ownedTable).Select(t => t.Status).SingleAsync())
            .Should().Be(TableStatus.Occupied);

        // Closing the split ticket too finally frees the table.
        Ticket split = await _context.Tickets.SingleAsync(t => t.Id == splitId);
        split.Status = TicketStatus.Closed;
        await _context.SaveChangesAsync();

        await TicketTableStatusSynchronizer.RefreshAsync(
            _context, new[] { _ownedTable }, _now, CancellationToken.None);

        (await _context.Tables.AsNoTracking()
            .Where(t => t.Id == _ownedTable).Select(t => t.Status).SingleAsync())
            .Should().Be(TableStatus.Available);
    }

    [Fact]
    public async Task OpenTicket_IsRejected_WhenOnlyASplitTicketHoldsTheTable()
    {
        await SplitInPlaceAsync();

        var ownerAssignments = await _context.TicketTableAssignments
            .Where(a => a.TicketId == _ownerTicketId).ToListAsync();
        _context.TicketTableAssignments.RemoveRange(ownerAssignments);
        Ticket owner = await _context.Tickets.SingleAsync(t => t.Id == _ownerTicketId);
        owner.Status = TicketStatus.Closed;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var handler = new OpenT.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            OperationGuard(),
            Substitute.For<IVersionService>(),
            ModeService(TicketTableMode.Restaurant),
            new PostgresTableRowLockService(_context),
            TicketTableTestDoubles.AllowHold());

        var result = await handler.Handle(
            new OpenT.Command(_ownedTable, 2, null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.TableAlreadyOwned");
    }

    /// <summary>AC-27: checking a reservation in must not seat a new party on top of a resident split ticket.</summary>
    [Fact]
    public async Task SeatReservation_IsRejected_WhenOnlyASplitTicketHoldsTheTable()
    {
        await SplitInPlaceAsync();

        var ownerAssignments = await _context.TicketTableAssignments
            .Where(a => a.TicketId == _ownerTicketId).ToListAsync();
        _context.TicketTableAssignments.RemoveRange(ownerAssignments);
        Ticket owner = await _context.Tickets.SingleAsync(t => t.Id == _ownerTicketId);
        owner.Status = TicketStatus.Closed;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        int counterId = await _context.Counters.Select(c => c.Id).SingleAsync();
        var reservation = new Rpom.Domain.Reservation.Reservation
        {
            Code = "R-TEST",
            CounterId = counterId,
            CustomerName = "Khách",
            CustomerPhone = "0900000000",
            GuestCount = 2,
            TargetTime = _now,
            Status = ReservationStatus.Booked,
            CreatedByStaffId = _staffId,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.Reservations.Add(reservation);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var handler = new SeatT.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            OperationGuard(),
            Substitute.For<IConfigValueService>(),
            Substitute.For<IVersionService>(),
            ModeService(TicketTableMode.Restaurant),
            new PostgresTableRowLockService(_context),
            TicketTableTestDoubles.AllowHold());

        var result = await handler.Handle(
            new SeatT.Command(reservation.Id, _ownedTable, [new SeatT.SeatTable(_ownedTable, 2)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Reservation.SeatTableOccupied");
        (await _context.Tickets.AsNoTracking().AnyAsync(t => t.ReservationId == reservation.Id))
            .Should().BeFalse();
        (await _context.TicketTableAssignments.AsNoTracking()
            .AnyAsync(a => a.TableId == _ownedTable && a.TicketId != _ownerTicketId))
            .Should().BeFalse();
    }

    [Fact]
    public async Task SplitTicket_RejectsRefundLine()
    {
        long splitId = await SplitInPlaceAsync();
        int cartItemsBefore = await _context.CartItems.CountAsync();

        var handler = new Rpom.Application.Cashier.AddRefundLine.AddRefundLine.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            OperationGuard(),
            Substitute.For<ICartRecomputeService>(),
            Substitute.For<IVersionService>());

        var result = await handler.Handle(
            new Rpom.Application.Cashier.AddRefundLine.AddRefundLine.Command(
                splitId, _orderItemId, 1m, 1, null),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitTicketReadOnly");
        (await _context.CartItems.CountAsync()).Should().Be(cartItemsBefore);
    }

    [Fact]
    public async Task SplitTicket_ClosesAndRecordsTheRealTable()
    {
        long splitId = await SplitInPlaceAsync();

        var handler = new Rpom.Application.Cashier.CloseTicket.CloseTicket.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            OperationGuard(),
            Substitute.For<IVersionService>(),
            Substitute.For<IPrintJobEnqueuer>(),
            Substitute.For<IConfigValueService>(),
            new PostgresTableRowLockService(_context));

        var result = await handler.Handle(
            new Rpom.Application.Cashier.CloseTicket.CloseTicket.Command(splitId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var invoice = await _context.TicketInvoices.AsNoTracking()
            .SingleAsync(i => i.TicketId == splitId);
        invoice.TableId.Should().Be(_ownedTable);
        invoice.TableCode.Should().Be("A01");

        // The owner is still open, so the table must not be released.
        await TicketTableStatusSynchronizer.RefreshAsync(
            _context, new[] { _ownedTable }, _now, CancellationToken.None);
        (await _context.Tables.AsNoTracking()
            .Where(t => t.Id == _ownedTable).Select(t => t.Status).SingleAsync())
            .Should().Be(TableStatus.Occupied);
    }

    [Fact]
    public async Task SplitTicket_CannotClaimAnEmptyTableThroughTableManagement()
    {
        long splitId = await SplitInPlaceAsync();

        var handler = new Rpom.Application.Cashier.SetTicketTables.SetTicketTables.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            OperationGuard(),
            ModeService(TicketTableMode.Restaurant),
            new PostgresTableRowLockService(_context),
            TicketTableTestDoubles.AllowHold(),
            Substitute.For<IVersionService>(),
            Substitute.For<ITicketRecomputeService>(),
            Substitute.For<IConfigValueService>());

        // Command(long TicketId, int PrimaryTableId, IReadOnlyList<int> TableIds)
        var result = await handler.Handle(
            new Rpom.Application.Cashier.SetTicketTables.SetTicketTables.Command(
                splitId, _emptyTable, [_emptyTable]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TicketTable.SplitTicketCannotOwnTables");
        (await _context.TicketTableAssignments.AsNoTracking()
            .AnyAsync(a => a.TicketId == splitId)).Should().BeFalse();
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == splitId).Select(t => t.TableId).SingleAsync())
            .Should().Be(_ownedTable);
    }

    [Fact]
    public async Task SplitTicket_MergesBackIntoItsParent()
    {
        long splitId = await SplitInPlaceAsync();

        var result = await MergeHandler().Handle(
            new MergeT.Command(splitId, _ownerTicketId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == splitId).Select(t => t.Status).SingleAsync())
            .Should().Be(TicketStatus.Cancelled);
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == _ownerTicketId).Select(t => t.GuestCount).SingleAsync())
            .Should().Be(4);
        (await _context.TicketTableAssignments.AsNoTracking()
            .SingleAsync(a => a.TableId == _ownedTable)).TicketId.Should().Be(_ownerTicketId);
    }

    [Fact]
    public async Task SplitTicket_CannotMergeIntoAnUnrelatedTicket()
    {
        long splitId = await SplitInPlaceAsync();
        long stranger = await SeedOwningTicketAsync(_emptyTable, "T-STRANGER");

        var result = await MergeHandler().Handle(
            new MergeT.Command(splitId, stranger), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitTicketMergeMustTargetParent");
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == splitId).Select(t => t.Status).SingleAsync())
            .Should().Be(TicketStatus.Open);
    }

    [Fact]
    public async Task OwnerCannotMergeIntoItsSplitTicket()
    {
        long splitId = await SplitInPlaceAsync();

        var result = await MergeHandler().Handle(
            new MergeT.Command(_ownerTicketId, splitId), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitTicketCannotBeMergeDestination");
        (await _context.TicketTableAssignments.AsNoTracking()
            .SingleAsync(a => a.TableId == _ownedTable)).TicketId.Should().Be(_ownerTicketId);
    }

    [Fact]
    public async Task MergingOnTheSameTable_KeepsTheCashiersLock()
    {
        long splitId = await SplitInPlaceAsync();
        _context.TableLocks.Add(new TableLock
        {
            TableId = _ownedTable, StaffAccountId = _staffId, StaffName = "Thu ngân",
            AcquiredAt = _now, LastHeartbeatAt = _now
        });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var result = await MergeHandler().Handle(
            new MergeT.Command(splitId, _ownerTicketId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.TableLocks.AsNoTracking()
            .AnyAsync(l => l.TableId == _ownedTable && l.StaffAccountId == _staffId))
            .Should().BeTrue();
    }

    [Fact]
    public async Task ModeSwitchToQuickService_IsBlocked_WhileASplitTicketIsOpen()
    {
        await SplitInPlaceAsync();

        var guard = new Rpom.Application.Configuration.TicketTableModeTransitionGuard(_context);

        Result result = await guard.ValidateAsync(
            Rpom.Application.Configuration.ConfigCodes.TicketAllowMultipleOpenTicketsPerTable,
            currentValue: "false",
            targetValue: "true",
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Config.TicketTableModeConflict");
    }

    [Fact]
    public async Task FloorPlan_ListsTheSplitTicketOnItsTable()
    {
        long splitId = await SplitInPlaceAsync();
        int counterId = await _context.Counters.Select(c => c.Id).SingleAsync();

        var handler = new FloorT.Handler(
            _context, Clock(), Substitute.For<IConfigValueService>(),
            ModeService(TicketTableMode.Restaurant));

        var result = await handler.Handle(new FloorT.Query(counterId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var table = result.Value.Areas.SelectMany(a => a.Tables).Single(t => t.TableId == _ownedTable);
        table.Status.Should().Be("OCCUPIED");
        table.OpenTicketCount.Should().Be(2);

        // With the owner closed, the split ticket is the only thing left and must still show.
        var ownerAssignments = await _context.TicketTableAssignments
            .Where(a => a.TicketId == _ownerTicketId).ToListAsync();
        _context.TicketTableAssignments.RemoveRange(ownerAssignments);
        Ticket owner = await _context.Tickets.SingleAsync(t => t.Id == _ownerTicketId);
        owner.Status = TicketStatus.Closed;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var after = await handler.Handle(new FloorT.Query(counterId), CancellationToken.None);
        var reloaded = after.Value.Areas.SelectMany(a => a.Tables).Single(t => t.TableId == _ownedTable);
        reloaded.OpenTicketCount.Should().Be(1);
        reloaded.OwnershipRole.Should().Be("SPLIT");
        reloaded.LatestTicket!.TicketId.Should().Be(splitId);
    }

    [Fact]
    public async Task TicketsOnTable_IncludeTheSplitTicketWithItsParent()
    {
        long splitId = await SplitInPlaceAsync();

        var handler = new OnTableT.Handler(_context, Clock());
        var result = await handler.Handle(new OnTableT.Query(_ownedTable), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Tickets.Should().HaveCount(2);

        var split = result.Value.Tickets.Single(t => t.TicketId == splitId);
        split.OwnershipRole.Should().Be("SPLIT");
        split.SplitFromTicketId.Should().Be(_ownerTicketId);

        var owner = result.Value.Tickets.Single(t => t.TicketId == _ownerTicketId);
        owner.OwnershipRole.Should().Be("PRIMARY");
        owner.SplitFromTicketId.Should().BeNull();
    }

    // ── helpers ──────────────────────────────────────────────────────────────

    private SplitT.Handler SplitHandler(IReservationHoldGuard? hold = null) => new(
        _context,
        CurrentStaff(),
        Clock(),
        OperationGuard(),
        Substitute.For<IConfigValueService>(),
        Substitute.For<ITicketRecomputeService>(),
        Substitute.For<IRefreshPaymentTotalsService>(),
        Substitute.For<IVersionService>(),
        ModeService(TicketTableMode.Restaurant),
        new PostgresTableRowLockService(_context),
        hold ?? TicketTableTestDoubles.AllowHold());

    /// <summary>Runs the real split handler so later tests exercise a genuine split ticket.</summary>
    [Fact]
    public async Task GuestCountCanBeCorrected_UnblockingASplit()
    {
        // A ticket opened with one guest can never satisfy 1 <= moved < guests, so correcting the
        // count is the only way out — and until now there was no way to correct it.
        Ticket owner = await _context.Tickets.SingleAsync(t => t.Id == _ownerTicketId);
        owner.GuestCount = 1;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var blocked = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);
        blocked.IsFailure.Should().BeTrue();
        blocked.Error.Code.Should().Be("Ticket.SplitMovedGuestCountInvalid");

        var corrected = await GuestCountHandler().Handle(
            new GuestT.Command(_ownerTicketId, 4), CancellationToken.None);
        corrected.IsSuccess.Should().BeTrue();
        corrected.Value.GuestCount.Should().Be(4);

        var allowed = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);
        allowed.IsSuccess.Should().BeTrue();
        await AssertGuestsAsync(allowed.Value.DestinationTicketId, 3, 1);
    }

    [Fact]
    public async Task GuestCountCannotBeChangedOnAClosedTicket()
    {
        Ticket owner = await _context.Tickets.SingleAsync(t => t.Id == _ownerTicketId);
        owner.Status = TicketStatus.Closed;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        var result = await GuestCountHandler().Handle(
            new GuestT.Command(_ownerTicketId, 6), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.NotOpen");
    }

    [Fact]
    public async Task GuestCountCanBeCorrectedOnASplitTicket()
    {
        // A split ticket is frozen for item flow but stays open for settlement, and guest count is
        // invoice information — like buyer details, which are also editable.
        long splitId = await SplitInPlaceAsync(movedGuests: 2);

        var result = await GuestCountHandler().Handle(
            new GuestT.Command(splitId, 3), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == splitId).Select(t => t.GuestCount).SingleAsync())
            .Should().Be(3);
    }

    private GuestT.Handler GuestCountHandler() => new(
        _context, Clock(), CurrentStaff(), Substitute.For<IVersionService>());

    private async Task AssertGuestsAsync(long destinationTicketId, short sourceGuests, short destGuests)
    {
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == _ownerTicketId).Select(t => t.GuestCount).SingleAsync())
            .Should().Be(sourceGuests);
        (await _context.Tickets.AsNoTracking()
            .Where(t => t.Id == destinationTicketId).Select(t => t.GuestCount).SingleAsync())
            .Should().Be(destGuests);
    }

    [Fact]
    public async Task FullyRefundedItem_CannotBeSplit()
    {
        await SeedRefundLineAsync(quantity: -2m);   // seed line has quantity 2 → net 0

        var result = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitItemFullyRefunded");
    }

    [Fact]
    public async Task PartlyRefundedItem_CapsAtNetQuantity()
    {
        await SeedRefundLineAsync(quantity: -1m);   // 2 ordered, 1 returned → net 1

        var result = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 2)]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.SplitQuantityExceeds");
    }

    [Fact]
    public async Task TakingTheWholeRemainder_LeavesTheRefundOnTheSourceTicket()
    {
        long refundId = await SeedRefundLineAsync(quantity: -1m);   // 2 ordered, 1 returned → net 1

        var result = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 1)]),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        long splitId = result.Value.DestinationTicketId;

        // A return happened on the SOURCE ticket, to that ticket's customer. Carrying the negative
        // line across used to give the new ticket a refund it never had, and left the source with
        // no record that the dish was ever ordered there.
        OrderItem original = await _context.OrderItems.AsNoTracking().SingleAsync(o => o.Id == _orderItemId);
        original.TicketId.Should().Be(_ownerTicketId, "the ordered line never leaves its ticket");
        original.Quantity.Should().Be(1m, "2 ordered minus 1 split — the gross, not the net");
        original.Status.Should().NotBe(OrderItemStatus.Cancelled, "quantity is still positive");

        OrderItem refund = await _context.OrderItems.AsNoTracking().SingleAsync(o => o.Id == refundId);
        refund.TicketId.Should().Be(_ownerTicketId);
        refund.Quantity.Should().Be(-1m, "the return is untouched");

        // Destination gets a fresh positive line only.
        var moved = await _context.OrderItems.AsNoTracking()
            .Where(o => o.TicketId == splitId).ToListAsync();
        moved.Should().ContainSingle();
        moved[0].Quantity.Should().Be(1m);
        moved[0].Id.Should().NotBe(_orderItemId);
        moved[0].OriginalOrderItemId.Should().BeNull("it is an order, not a return");
    }

    [Fact]
    public async Task SplittingEverythingWithNoRefund_CancelsTheEmptiedLineButKeepsTheBatch()
    {
        var result = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, 1,
                [new SplitT.SplitItemInput(_orderItemId, 2)]),   // seeded line is 2, no refund
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        OrderItem original = await _context.OrderItems.AsNoTracking().SingleAsync(o => o.Id == _orderItemId);
        original.TicketId.Should().Be(_ownerTicketId, "the line stays as the record of what was sent");
        original.Quantity.Should().Be(2m,
            "a CANCELLED line carries the quantity it cancelled, like CancelOrderItem's full-line cancel — "
            + "draining it to 0 hides the line from every screen that sizes the cancelled row by quantity");
        original.Status.Should().Be(OrderItemStatus.Cancelled);
        original.CancelledAt.Should().NotBeNull();
        original.CancellationNote.Should().Contain("Tách");

        var moved = await _context.OrderItems.AsNoTracking()
            .Where(o => o.TicketId == result.Value.DestinationTicketId).ToListAsync();
        moved.Should().ContainSingle().Which.Quantity.Should().Be(2m);
    }

    /// <summary>Adds a returned line against the seeded order item. Quantity must be negative.</summary>
    private async Task<long> SeedRefundLineAsync(decimal quantity)
    {
        OrderItem original = await _context.OrderItems.AsNoTracking()
            .SingleAsync(o => o.Id == _orderItemId);
        var refund = new OrderItem
        {
            OrderId = original.OrderId,
            TicketId = original.TicketId,
            ItemId = original.ItemId,
            ItemCode = original.ItemCode,
            ItemName = original.ItemName,
            UomId = original.UomId,
            UomCode = original.UomCode,
            UomName = original.UomName,
            OriginalOrderItemId = original.Id,
            Quantity = quantity,
            UnitPrice = original.UnitPrice,
            LineSubtotal = quantity * original.UnitPrice,
            LineTotal = quantity * original.UnitPrice,
            VatPercent = original.VatPercent,
            Status = OrderItemStatus.Done,
            SentAt = _now,
            DoneAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now,
        };
        _context.OrderItems.Add(refund);
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        return refund.Id;
    }

    private async Task<long> SplitInPlaceAsync(decimal quantity = 1m, short movedGuests = 1)
    {
        var result = await SplitHandler().Handle(
            new SplitT.Command(
                _ownerTicketId, null, _ownedTable, null, movedGuests,
                [new SplitT.SplitItemInput(_orderItemId, quantity)]),
            CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        _context.ChangeTracker.Clear();
        return result.Value.DestinationTicketId;
    }

    private MergeT.Handler MergeHandler() => new(
        _context,
        CurrentStaff(),
        Clock(),
        OperationGuard(),
        Substitute.For<IConfigValueService>(),
        Substitute.For<ITicketRecomputeService>(),
        Substitute.For<IRefreshPaymentTotalsService>(),
        Substitute.For<IVersionService>(),
        ModeService(TicketTableMode.Restaurant),
        new PostgresTableRowLockService(_context));

    private async Task<long> SeedOwningTicketAsync(int tableId, string code)
    {
        Ticket owner = await _context.Tickets.AsNoTracking().SingleAsync(t => t.Id == _ownerTicketId);
        var ticket = new Ticket
        {
            Code = code, TableId = tableId, AreaId = owner.AreaId, CounterId = owner.CounterId,
            CashDrawerSessionId = owner.CashDrawerSessionId, ShiftId = owner.ShiftId,
            GuestCount = 2, Status = TicketStatus.Open, OpenedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();
        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = ticket.Id, TableId = tableId, IsPrimary = true, AssignedAt = _now
        });
        Table table = await _context.Tables.SingleAsync(t => t.Id == tableId);
        table.Status = TableStatus.Occupied;
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();
        return ticket.Id;
    }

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
        var area = new Area
        {
            Counter = counter, Name = "Khu A", IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m,
            CreatedAt = _now, UpdatedAt = _now
        };
        var owned = NewTable(area, "A01");
        var empty = NewTable(area, "A02");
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
        var mergeReason = new CancellationReason
        {
            Code = "MERGE", Name = "Gộp phiếu", IsActive = true,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(role, staff, counter, area, owned, empty, shift, uom, item, mergeReason);
        await _context.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();

        var owner = new Ticket
        {
            Code = "T-OWNER", TableId = owned.Id, AreaId = area.Id, CounterId = counter.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id, GuestCount = 4,
            Status = TicketStatus.Open, OpenedAt = _now, CreatedAt = _now, UpdatedAt = _now
        };
        _context.Tickets.Add(owner);
        await _context.SaveChangesAsync();

        _context.TicketTableAssignments.Add(new TicketTableAssignment
        {
            TicketId = owner.Id, TableId = owned.Id, IsPrimary = true, AssignedAt = _now
        });
        var order = new Order
        {
            TicketId = owner.Id, OrderNumber = 1, Status = OrderStatus.Done, SentAt = _now,
            CreatedByStaffId = staff.Id, CreatedAt = _now, UpdatedAt = _now
        };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var orderItem = new OrderItem
        {
            OrderId = order.Id, TicketId = owner.Id, ItemId = item.Id, ItemCode = item.Code,
            ItemName = item.Name, UomId = uom.Id, UomCode = uom.Code, UomName = uom.Name,
            Quantity = 2, UnitPrice = 50_000m, LineSubtotal = 100_000m, LineTotal = 108_000m,
            VatPercent = 8m, Status = OrderItemStatus.Done, SentAt = _now, DoneAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _context.OrderItems.Add(orderItem);
        owned.Status = TableStatus.Occupied;
        await _context.SaveChangesAsync();

        _staffId = staff.Id;
        _ownedTable = owned.Id;
        _emptyTable = empty.Id;
        _ownerTicketId = owner.Id;
        _orderItemId = orderItem.Id;
        _context.ChangeTracker.Clear();
    }

    private Table NewTable(Area area, string code) => new()
    {
        Area = area, Code = code, SeatCount = 4, Status = TableStatus.Available,
        IsActive = true, CreatedAt = _now, UpdatedAt = _now
    };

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
}
