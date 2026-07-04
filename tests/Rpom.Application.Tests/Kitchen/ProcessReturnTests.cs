using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Kitchen.GetKitchenOrders;
using Rpom.Application.Kitchen.ProcessReturnItem;
using Rpom.Application.Kitchen.StartCookOrderItem;
using Rpom.Domain.Access;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Inventory;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     Kitchen process-return flow: per-ingredient restock, BOM cap, idempotency, and the set menu
///     per-component lifecycle (parent finishes only when every kitchen-routed component is returned).
/// </summary>
public sealed class ProcessReturnTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private int _staffId, _stationA, _stationB, _tableId, _areaId, _counterId, _shiftId;
    private long _drawerId;
    private int _flourId, _meatId, _waterId, _dishId, _compAId, _compBId, _comboId;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    // ---------------- Single (non-set) line ----------------

    [Fact]
    public async Task Single_RestockFull_RecipeDish_AddsBomMaterials_AndMarksDone()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        var res = await Handler().Handle(Full(refundId), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Status.Should().Be(OrderItemStatus.Done);
        res.Value.IsSetMenu.Should().BeFalse();

        // BOM: dish→flour x2, dish→meat x1; returned 2 units.
        (await StockOf(_flourId)).Should().Be(104m); // 100 + 2*2
        (await StockOf(_meatId)).Should().Be(102m);  // 100 + 1*2
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Done);
    }

    [Fact]
    public async Task Single_Specific_RestocksOnlyGivenIngredient_WithinCap()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        var res = await Handler().Handle(
            Specific(refundId, (_flourId, 1m)), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await StockOf(_flourId)).Should().Be(101m); // only +1
        (await StockOf(_meatId)).Should().Be(100m);  // untouched
    }

    [Fact]
    public async Task Single_Specific_EmptyList_RestocksNothing_ButCloses()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        var res = await Handler().Handle(
            new ProcessReturnItem.Command(refundId, false, null, [], []), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await StockOf(_flourId)).Should().Be(100m);
        (await StockOf(_meatId)).Should().Be(100m);
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Done);
    }

    [Fact]
    public async Task Single_Specific_ExceedingBomCap_Fails_NoMutation()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        var res = await Handler().Handle(
            Specific(refundId, (_flourId, 999m)), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.ReturnQuantityExceedsBom");
        (await StockOf(_flourId)).Should().Be(100m);
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Pending);
    }

    [Fact]
    public async Task Single_Specific_UnknownIngredient_Fails()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        // water is not part of dish's BOM.
        var res = await Handler().Handle(
            Specific(refundId, (_waterId, 1m)), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.ReturnIngredientInvalid");
    }

    [Fact]
    public async Task Single_WrongStation_Fails()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        var res = await Handler(_stationB).Handle(Full(refundId), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.WrongStation");
    }

    [Fact]
    public async Task Single_SecondCall_Fails_AndDoesNotDoubleRestock()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 2m);

        (await Handler().Handle(Full(refundId), CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await StockOf(_flourId)).Should().Be(104m);

        var second = await Handler().Handle(Full(refundId), CancellationToken.None);
        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("OrderItem.ReturnNotActionable");
        (await StockOf(_flourId)).Should().Be(104m); // unchanged
    }

    [Fact]
    public async Task Single_StockableSelf_RestocksItself()
    {
        // water is IsStockable, no recipe → restock the item itself.
        long refundId = await SeedSingleRefundAsync(_waterId, _stationA, qty: 3m);

        var res = await Handler().Handle(Full(refundId), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await StockOf(_waterId)).Should().Be(103m); // 100 + 3
    }

    [Fact]
    public async Task Single_WithComponentsPayload_Fails_NotSetMenu()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 1m);

        var res = await Handler().Handle(new ProcessReturnItem.Command(
            refundId, true, null, [],
            [new ProcessReturnItem.ComponentReturn(123, true, [])]), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.ReturnNotSetMenu");
    }

    // ---------------- Set menu ----------------

    [Fact]
    public async Task Set_Partial_ThenComplete_FlipsParentOnlyWhenAllStationsDone()
    {
        var (refundId, detA, detB) = await SeedSetRefundAsync(qty: 1m);

        // Station A processes its component → parent stays PROCESSING (B still pending).
        var first = await Handler(_stationA).Handle(new ProcessReturnItem.Command(
            refundId, false, null, [],
            [new ProcessReturnItem.ComponentReturn(detA, true, [])]), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        first.Value.IsSetMenu.Should().BeTrue();
        first.Value.ProcessedComponents.Should().Be(1);
        first.Value.RemainingComponents.Should().Be(1);
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Processing);
        (await StockOf(_flourId)).Should().Be(101m); // compA→flour x1
        (await DetailStatus(detA)).Should().Be(OrderItemStatus.Done);
        (await DetailStatus(detB)).Should().Be(OrderItemStatus.Pending);

        // Station B processes its component → all done → parent DONE.
        var second = await Handler(_stationB).Handle(new ProcessReturnItem.Command(
            refundId, false, null, [],
            [new ProcessReturnItem.ComponentReturn(detB, true, [])]), CancellationToken.None);

        second.IsSuccess.Should().BeTrue();
        second.Value.RemainingComponents.Should().Be(0);
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Done);
        (await StockOf(_meatId)).Should().Be(101m); // compB→meat x1
    }

    [Fact]
    public async Task Set_MustSubmitAllStationComponents()
    {
        // Two components both at station A; submitting only one → incomplete.
        var (refundId, detA1, _) = await SeedSetRefundAsync(qty: 1m, bothStationA: true);

        var res = await Handler(_stationA).Handle(new ProcessReturnItem.Command(
            refundId, false, null, [],
            [new ProcessReturnItem.ComponentReturn(detA1, true, [])]), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.ReturnComponentsIncomplete");
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Pending);
    }

    [Fact]
    public async Task Set_NoComponentsForStation_NotActionable()
    {
        // Station B has no component on this set (both at A).
        var (refundId, _, _) = await SeedSetRefundAsync(qty: 1m, bothStationA: true);

        var res = await Handler(_stationB).Handle(new ProcessReturnItem.Command(
            refundId, false, null, [], []), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.ReturnNotActionable");
    }

    // ---------------- KDS visibility + cook guard ----------------

    [Fact]
    public async Task Kds_IncludesReturnLine_FlaggedIsReturn()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 1m);

        var res = await new GetKitchenOrders.Handler(_ctx, Staff(_stationA))
            .Handle(new GetKitchenOrders.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var items = res.Value.Areas.SelectMany(a => a.Orders).SelectMany(o => o.Items).ToList();
        items.Should().Contain(i => i.Id == refundId && i.IsReturn);
    }

    [Fact]
    public async Task StartCook_OnReturnLine_Fails()
    {
        long refundId = await SeedSingleRefundAsync(_dishId, _stationA, qty: 1m);

        var res = await new StartCookOrderItem.Handler(_ctx, Staff(_stationA), Clock(),
                Substitute.For<IVersionService>(),
                new StockMovementService(_ctx, Clock(), new UomConverter(_ctx)))
            .Handle(new StartCookOrderItem.Command([refundId]), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("OrderItem.CannotCookReturn");
        (await RefundStatus(refundId)).Should().Be(OrderItemStatus.Pending); // untouched
    }

    // ---------------- helpers ----------------

    private ProcessReturnItem.Handler Handler(int? station = null) =>
        new(_ctx, Staff(station ?? _stationA), Clock(),
            new StockMovementService(_ctx, Clock(), new UomConverter(_ctx)),
            Substitute.For<IVersionService>());

    private static ProcessReturnItem.Command Full(long refundId) =>
        new(refundId, true, null, [], []);

    private static ProcessReturnItem.Command Specific(long refundId, params (int itemId, decimal qty)[] lines) =>
        new(refundId, false, null,
            lines.Select(l => new ProcessReturnItem.IngredientReturn(l.itemId, l.qty)).ToList(), []);

    private async Task<decimal> StockOf(int itemId) =>
        await _ctx.ItemStocks.Where(s => s.ItemId == itemId).Select(s => s.CurrentQty).FirstAsync();

    private async Task<string> RefundStatus(long id) =>
        await _ctx.OrderItems.Where(o => o.Id == id).Select(o => o.Status).FirstAsync();

    private async Task<string> DetailStatus(int id) =>
        await _ctx.OrderItemDetails.Where(d => d.Id == id).Select(d => d.Status).FirstAsync();

    private ICurrentStaff Staff(int station)
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        s.KitchenStationId.Returns(station);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }

    /// <summary>Creates an OPEN ticket + SENT order, a positive original line, and a negative refund line.</summary>
    private async Task<long> SeedSingleRefundAsync(int itemId, int station, decimal qty)
    {
        var now = DateTime.UtcNow;
        (long ticketId, long orderId) = await NewSentOrderAsync(now);

        var original = NewOrderItem(orderId, ticketId, itemId, station, qty, OrderItemStatus.Done, now);
        _ctx.OrderItems.Add(original);
        await _ctx.SaveChangesAsync();

        var refund = NewOrderItem(orderId, ticketId, itemId, station, -qty, OrderItemStatus.Pending, now);
        refund.OriginalOrderItemId = original.Id;
        _ctx.OrderItems.Add(refund);
        await _ctx.SaveChangesAsync();
        return refund.Id;
    }

    /// <summary>Creates a set-menu refund line (combo) with two components (A+B by default, or both A).</summary>
    private async Task<(long refundId, int detA, int detB)> SeedSetRefundAsync(decimal qty, bool bothStationA = false)
    {
        var now = DateTime.UtcNow;
        (long ticketId, long orderId) = await NewSentOrderAsync(now);

        var original = NewOrderItem(orderId, ticketId, _comboId, null, qty, OrderItemStatus.Done, now);
        _ctx.OrderItems.Add(original);
        await _ctx.SaveChangesAsync();

        var refund = NewOrderItem(orderId, ticketId, _comboId, null, -qty, OrderItemStatus.Pending, now);
        refund.OriginalOrderItemId = original.Id;
        _ctx.OrderItems.Add(refund);
        await _ctx.SaveChangesAsync();

        var detA = NewDetail(refund.Id, _compAId, _stationA, now);
        var detB = NewDetail(refund.Id, bothStationA ? _compAId : _compBId,
            bothStationA ? _stationA : _stationB, now);
        _ctx.OrderItemDetails.AddRange(detA, detB);
        await _ctx.SaveChangesAsync();
        return (refund.Id, detA.Id, detB.Id);
    }

    private async Task<(long ticketId, long orderId)> NewSentOrderAsync(DateTime now)
    {
        var ticket = new Ticket
        {
            Code = $"TK-{Guid.NewGuid():N}".Substring(0, 12),
            TableId = _tableId, AreaId = _areaId, CounterId = _counterId,
            CashDrawerSessionId = _drawerId, ShiftId = _shiftId,
            Status = TicketStatus.Open, OpenedAt = now, CreatedAt = now, UpdatedAt = now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var order = new Order
        {
            TicketId = ticket.Id, OrderNumber = 1, Status = OrderStatus.Sent,
            SentAt = now, CreatedByStaffId = _staffId, CreatedAt = now, UpdatedAt = now
        };
        _ctx.Orders.Add(order);
        await _ctx.SaveChangesAsync();
        return (ticket.Id, order.Id);
    }

    private OrderItem NewOrderItem(long orderId, long ticketId, int itemId, int? station,
        decimal qty, string status, DateTime now) => new()
    {
        OrderId = orderId, TicketId = ticketId, ItemId = itemId,
        ItemCode = "X", ItemName = "X", UomId = UomId(), UomCode = "u", UomName = "u",
        Quantity = qty, KitchenStationId = station, Status = status,
        SentAt = now, CreatedAt = now, UpdatedAt = now
    };

    private OrderItemDetail NewDetail(long orderItemId, int itemId, int station, DateTime now) => new()
    {
        OrderItemId = orderItemId, ItemId = itemId, ItemName = "C",
        ComponentType = ComponentType.MainComponent, Quantity = 1m,
        KitchenStationId = station, Status = OrderItemStatus.Pending,
        CreatedAt = now, UpdatedAt = now
    };

    private int _uomId;
    private int UomId() => _uomId;

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "KITCHEN", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "k", PasswordHash = "x", FullName = "Bếp", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 0m, ServiceChargeVatPercent = 0m, CreatedAt = now, UpdatedAt = now };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        var drawer = new CashDrawerSession { Counter = counter, OpenedByStaffAccountId = 0, Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now };
        var stationA = new KitchenStation { Code = "KA", Name = "Bếp nóng", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var stationB = new KitchenStation { Code = "KB", Name = "Bếp lạnh", IsActive = true, CreatedAt = now, UpdatedAt = now };

        var uom = new Uom { Code = "u", Name = "Đơn vị", IsActive = true, CreatedAt = now, UpdatedAt = now };

        var flour = new Item { Code = "FLOUR", Name = "Bột", BaseUom = uom, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var meat = new Item { Code = "MEAT", Name = "Thịt", BaseUom = uom, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var water = new Item { Code = "WATER", Name = "Nước", BaseUom = uom, IsStockable = true, HasRecipe = false, KitchenStation = stationA, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dish = new Item { Code = "DISH", Name = "Món", BaseUom = uom, IsStockable = false, HasRecipe = true, KitchenStation = stationA, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var compA = new Item { Code = "CA", Name = "TP A", BaseUom = uom, IsStockable = false, HasRecipe = true, KitchenStation = stationA, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var compB = new Item { Code = "CB", Name = "TP B", BaseUom = uom, IsStockable = false, HasRecipe = true, KitchenStation = stationB, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var combo = new Item { Code = "COMBO", Name = "Combo", BaseUom = uom, IsStockable = false, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, counter, area, table, shift, stationA, stationB, uom,
            flour, meat, water, dish, compA, compB, combo);
        await _ctx.SaveChangesAsync();

        // SetMenu row = marker "combo is a SET_MENU" (§29) — required for isSet detection.
        _ctx.SetMenus.Add(new SetMenu { ItemId = combo.Id, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();

        _ctx.BomLines.AddRange(
            new BomLine { SellableItemId = dish.Id, MaterialItemId = flour.Id, Quantity = 2m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new BomLine { SellableItemId = dish.Id, MaterialItemId = meat.Id, Quantity = 1m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new BomLine { SellableItemId = compA.Id, MaterialItemId = flour.Id, Quantity = 1m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new BomLine { SellableItemId = compB.Id, MaterialItemId = meat.Id, Quantity = 1m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();

        drawer.OpenedByStaffAccountId = staff.Id;
        drawer.ShiftId = shift.Id;
        _ctx.Add(drawer);
        await _ctx.SaveChangesAsync();

        // Starting stock = 100 each, with a STOCK_IN movement so restock builds on top of 100.
        foreach (var matId in new[] { flour.Id, meat.Id, water.Id })
        {
            _ctx.StockMovements.Add(new StockMovement
            {
                ItemId = matId, MovementType = StockMovementType.StockIn, QtyInBase = 100m, BalanceAfter = 100m,
                ReferenceType = StockMovementReferenceType.Manual, CreatedByStaffId = staff.Id, CreatedAt = now
            });
            _ctx.ItemStocks.Add(new ItemStock { ItemId = matId, CurrentQty = 100m, LastMovementAt = now, UpdatedAt = now });
        }
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _stationA = stationA.Id; _stationB = stationB.Id;
        _tableId = table.Id; _areaId = area.Id; _counterId = counter.Id; _shiftId = shift.Id;
        _drawerId = drawer.Id; _uomId = uom.Id;
        _flourId = flour.Id; _meatId = meat.Id; _waterId = water.Id;
        _dishId = dish.Id; _compAId = compA.Id; _compBId = compB.Id; _comboId = combo.Id;
    }
}
