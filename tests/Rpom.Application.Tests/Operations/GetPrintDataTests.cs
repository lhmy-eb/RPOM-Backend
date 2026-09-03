using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Printing.GetPrintData;
using Rpom.Domain.Access;
using Rpom.Domain.Configuration;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class GetPrintDataTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private static readonly DateTime BaseTime = new(2026, 6, 30, 10, 0, 0, DateTimeKind.Utc);

    // Seeded FK graph
    private long _ticketId;
    private long _orderItemId;
    private int _counterId;
    private int _areaId;
    private int _tableId;
    private int _shiftId;
    private int _staffId;
    private int _itemId;
    private int _uomId;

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

        await SeedMinimalGraphAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private async Task SeedMinimalGraphAsync()
    {
        // Restaurant hierarchy
        var counter = new Counter
        {
            Name = "Quay A", DisplayOrder = 1, IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime
        };
        var area = new Area
        {
            Counter = counter,
            Name = "Tang 1",
            DisplayOrder = 1,
            IsActive = true,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 8m,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };
        var table = new Table
        {
            Area = area,
            Code = "T01",
            SeatCount = 4,
            Status = TableStatus.Available,
            IsActive = true,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };

        // Access
        var role = new Role
        {
            Code = "CASHIER", Name = "Thu ngan",
            IsSystemRole = true, IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime
        };
        var staff = new StaffAccount
        {
            Role = role,
            Username = "cashier1",
            PasswordHash = "hash",
            FullName = "Nguyen Van A",
            IsActive = true,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };

        // Shift + CashDrawerSession
        var shift = new Shift
        {
            Code = "S_MORNING", Name = "Ca sang",
            BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0),
            IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime
        };
        var drawer = new CashDrawerSession
        {
            Counter = counter,
            Shift = shift,
            OpenedByStaff = staff,
            OpenedAt = BaseTime,
            OpeningCash = 1000000m,
            Status = CashDrawerStatus.Open,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };

        // Item + Uom for TicketItemSum
        var uom = new Uom
        {
            Code = "cai", Name = "Cai", IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime
        };
        var item = new Item
        {
            Code = "BIA01", Name = "Bia Saigon",
            BaseUom = uom,
            VatPercent = 10m,
            IsStockable = false,
            IsActive = true,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };

        // Ticket — place counter/area/shift refs after saves
        _ctx.AddRange(counter, area, table, role, staff, shift, drawer, uom, item);
        await _ctx.SaveChangesAsync();

        _counterId = counter.Id;
        _areaId = area.Id;
        _tableId = table.Id;
        _shiftId = shift.Id;
        _staffId = staff.Id;
        _itemId = item.Id;
        _uomId = uom.Id;

        var ticket = new Ticket
        {
            Code = "T-2026-001",
            TableId = _tableId,
            AreaId = _areaId,
            CounterId = _counterId,
            ShiftId = _shiftId,
            CashDrawerSessionId = drawer.Id,
            GuestCount = 3,
            WaiterStaffId = _staffId,
            Status = TicketStatus.Open,
            OpenedAt = BaseTime,
            Subtotal = 150000m,
            DiscountAmount = 5000m,
            ServiceChargePercent = 4.8m,
            ServiceChargeAmount = 7200m,
            ServiceChargeVatPercent = 8m,
            VatAmount = 15076m,
            TotalAmount = 167276m,
            RoundingAdjustment = 0m,
            PaidAmount = 0m,
            ChangeAmount = 0m,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime,
            Version = 1
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();
        _ticketId = ticket.Id;

        // TicketItemSum
        var itemSum = new TicketItemSum
        {
            TicketId = _ticketId,
            ItemId = _itemId,
            ItemCode = item.Code,
            ItemName = item.Name,
            UomId = _uomId,
            UomCode = uom.Code,
            UomName = uom.Name,
            UnitPrice = 50000m,
            LineDiscountPercent = 0m,
            TicketDiscountPercent = 3.333333m,
            VatPercent = 10m,
            ServiceChargePercent = 4.8m,
            ServiceChargeVatPercent = 8m,
            TotalQuantity = 3,
            TotalLineSubtotal = 150000m,
            TotalDiscount = 5000m,
            TotalServiceCharge = 7200m,
            TotalVatItem = 14500m,
            TotalVatSc = 576m,
            TotalVat = 15076m,
            TotalAmount = 167276m,
            DisplayOrder = 1,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime
        };

        // ConfigValues — shop info
        var configs = new List<ConfigValue>
        {
            new() { Code = "restaurant.name", Value = "Nha Hang ABC", ValueType = "TEXT",
                UpdatedAt = BaseTime },
            new() { Code = "restaurant.address", Value = "123 Duong A, Q1", ValueType = "TEXT",
                UpdatedAt = BaseTime },
            new() { Code = "restaurant.phone", Value = "0123456789", ValueType = "TEXT",
                UpdatedAt = BaseTime },
            new() { Code = "restaurant.tax_code", Value = "1234567890", ValueType = "TEXT",
                UpdatedAt = BaseTime }
        };

        _ctx.AddRange(configs);
        _ctx.Add(itemSum);
        await _ctx.SaveChangesAsync();
    }

    private async Task SeedBepDataAsync()
    {
        // KitchenStation + Order + OrderItem for BEP test
        var station = new KitchenStation
        {
            Code = "BN", Name = "Bep Nong", IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime
        };
        _ctx.KitchenStations.Add(station);
        await _ctx.SaveChangesAsync();

        var order = new Order
        {
            TicketId = _ticketId,
            OrderNumber = 1,
            Status = OrderStatus.Sent,
            SentAt = BaseTime,
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime,
            Version = 1
        };
        _ctx.Orders.Add(order);
        await _ctx.SaveChangesAsync();

        var orderItem = new OrderItem
        {
            OrderId = order.Id,
            TicketId = _ticketId,
            ItemId = _itemId,
            ItemCode = "BIA01",
            ItemName = "Bia Saigon",
            UomId = _uomId,
            UomCode = "cai",
            UomName = "Cai",
            Quantity = 2,
            UnitPrice = 50000m,
            LineSubtotal = 100000m,
            LineTotal = 100000m,
            Status = OrderItemStatus.Pending,
            SentAt = BaseTime,
            KitchenStationId = station.Id,
            Notes = "Khong da",
            CreatedAt = BaseTime,
            UpdatedAt = BaseTime,
            Version = 1
        };
        _ctx.OrderItems.Add(orderItem);
        await _ctx.SaveChangesAsync();
        _orderItemId = orderItem.Id;
    }

    // ─────────── TAM_TINH test ───────────

    [Fact]
    public async Task TamTinh_returns_ticket_header_and_items()
    {
        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.TamTinh, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        // Shop
        result.Value.Shop.Name.Should().Be("Nha Hang ABC");
        result.Value.Shop.Address.Should().Be("123 Duong A, Q1");
        result.Value.Shop.Phone.Should().Be("0123456789");
        result.Value.Shop.TaxCode.Should().Be("1234567890");

        // Ticket — header level
        result.Value.Ticket.Should().NotBeNull();
        result.Value.Ticket!.Code.Should().Be("T-2026-001");
        result.Value.Ticket.TableCode.Should().Be("T01");
        result.Value.Ticket.AreaName.Should().Be("Tang 1");
        result.Value.Ticket.GuestCount.Should().Be(3);
        result.Value.Ticket.OpenedAt.Should().Be(BaseTime);
        result.Value.Ticket.WaiterName.Should().Be("Nguyen Van A");
        result.Value.Ticket.Subtotal.Should().Be(150000m);
        result.Value.Ticket.DiscountAmount.Should().Be(5000m);
        result.Value.Ticket.ServiceChargeAmount.Should().Be(7200m);
        result.Value.Ticket.VatAmount.Should().Be(15076m);
        result.Value.Ticket.TotalAmount.Should().Be(167276m);
        result.Value.Ticket.RoundingAdjustment.Should().Be(0m);
        result.Value.Ticket.PaidAmount.Should().Be(0m);
        result.Value.Ticket.ChangeAmount.Should().Be(0m);

        // Items — from TicketItemSum
        result.Value.Items.Should().NotBeNull();
        result.Value.Items.Should().HaveCount(2);
        var line = result.Value.Items![0];
        line.ItemName.Should().Be("Bia Saigon");
        line.Quantity.Should().Be(3);
        line.UomCode.Should().Be("cai");
        line.UnitPrice.Should().Be(50000m);
        line.TotalAmount.Should().Be(159500m);
        line.DiscountAmount.Should().Be(5000m);
        line.LineDiscountPercent.Should().Be(0m);
        line.TicketDiscountPercent.Should().Be(3.333333m);
        line.VatPercent.Should().Be(10m);
        line.VatAmount.Should().Be(14500m);
        line.DisplayOrder.Should().Be(1);

        var serviceCharge = result.Value.Items[1];
        serviceCharge.ItemName.Should().Be("Phí phục vụ");
        serviceCharge.Quantity.Should().Be(1m);
        serviceCharge.UomCode.Should().Be("LAN");
        serviceCharge.UnitPrice.Should().Be(7200m);
        serviceCharge.DiscountAmount.Should().Be(0m);
        serviceCharge.VatPercent.Should().Be(8m);
        serviceCharge.VatAmount.Should().Be(576m);
        serviceCharge.TotalAmount.Should().Be(7776m);
        result.Value.Items.Sum(x => x.TotalAmount).Should().Be(result.Value.Ticket.TotalAmount);

        // BEP-specific fields should be empty
        result.Value.Order.Should().BeNull();
        result.Value.Payments.Should().BeNull();
    }

    [Fact]
    public async Task TamTinh_prints_allocated_aggregate_service_charge_vat()
    {
        Ticket ticket = await _ctx.Tickets.SingleAsync(x => x.Id == _ticketId);
        ticket.ServiceChargeAmount = 8_010m;
        ticket.VatAmount = 15_141m;
        ticket.TotalAmount = 168_151m;

        TicketItemSum sum = await _ctx.TicketItemSums.SingleAsync(x => x.TicketId == _ticketId);
        sum.TotalServiceCharge = 8_010m;
        sum.TotalVatSc = 641m;
        sum.TotalVat = 15_141m;
        sum.TotalAmount = 168_151m;
        await _ctx.SaveChangesAsync();

        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.TamTinh, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var serviceCharge = result.Value.Items!.Single(x => x.ItemName == "Phí phục vụ");
        serviceCharge.UnitPrice.Should().Be(8_010m);
        serviceCharge.VatAmount.Should().Be(641m);
        serviceCharge.TotalAmount.Should().Be(8_651m);
        result.Value.Items!.Sum(x => x.TotalAmount).Should().Be(168_151m);
        result.Value.Ticket!.TotalAmount.Should().Be(168_151m);
    }

    [Fact]
    public async Task TamTinh_rejects_inconsistent_vat_components()
    {
        TicketItemSum sum = await _ctx.TicketItemSums.SingleAsync(x => x.TicketId == _ticketId);
        sum.TotalVatItem = 1m;
        await _ctx.SaveChangesAsync();

        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.TamTinh, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("BillingDocument.DataIntegrity");
    }

    // ─────────── BEP test ───────────

    [Fact]
    public async Task Bep_order_item_returns_shop_order_and_item()
    {
        await SeedBepDataAsync();

        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.Bep, PrintEntityType.OrderItem, _orderItemId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        // Shop
        result.Value.Shop.Name.Should().Be("Nha Hang ABC");

        // Order
        result.Value.Order.Should().NotBeNull();
        result.Value.Order!.OrderNumber.Should().Be(1);
        result.Value.Order.SentAt.Should().Be(BaseTime);
        result.Value.Order.TicketCode.Should().Be("T-2026-001");
        result.Value.Order.TableCode.Should().Be("T01");
        result.Value.Order.AreaName.Should().Be("Tang 1");

        // Items
        result.Value.Items.Should().NotBeNull();
        result.Value.Items.Should().ContainSingle();
        var line = result.Value.Items![0];
        line.ItemName.Should().Be("Bia Saigon");
        line.Quantity.Should().Be(2);
        line.UomCode.Should().Be("cai");
        line.Notes.Should().Be("Khong da");
        line.DiscountAmount.Should().Be(0m);
        line.LineDiscountPercent.Should().Be(0m);
        line.TicketDiscountPercent.Should().Be(0m);
        line.VatPercent.Should().Be(0m);
        line.VatAmount.Should().Be(0m);

        // TAM_TINH-specific fields should be empty
        result.Value.Ticket.Should().BeNull();
        result.Value.Payments.Should().BeNull();
    }

    // ─────────── KIEM_MON test ───────────

    [Fact]
    public async Task KiemMon_returns_items_and_quantities_without_money()
    {
        var handler = new GetPrintData.Handler(_ctx);

        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.KiemMon, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        GetPrintData.Response payload = result.Value;

        payload.Ticket.Should().NotBeNull();
        payload.Ticket!.Code.Should().NotBeNullOrEmpty();
        payload.Ticket.TableCode.Should().Be("T01");
        payload.Items.Should().ContainSingle();

        GetPrintData.ItemLine line = payload.Items!.Single();
        line.ItemName.Should().Be("Bia Saigon");
        line.Quantity.Should().Be(3m);
        line.UomCode.Should().Be("cai");

        // An item-check slip carries no money anywhere — not on the lines,
        // not in the header, and no payment block.
        line.UnitPrice.Should().Be(0m);
        line.TotalAmount.Should().Be(0m);
        line.DiscountAmount.Should().Be(0m);
        line.LineDiscountPercent.Should().Be(0m);
        line.TicketDiscountPercent.Should().Be(0m);
        line.VatPercent.Should().Be(0m);
        line.VatAmount.Should().Be(0m);
        payload.Ticket.TotalAmount.Should().Be(0m);
        payload.Ticket.VatAmount.Should().Be(0m);
        payload.Payments.Should().BeNull();
    }

    // ─────────── KET_THUC test ───────────

    [Fact]
    public async Task KetThuc_reads_the_invoice_snapshot_not_the_live_rows()
    {
        // The fixture's live TicketItemSum says "Bia Saigon" @ 50000 x3.
        // The frozen snapshot says otherwise — the receipt must follow the snapshot.
        var invoice = new TicketInvoice
        {
            TicketId = _ticketId,
            TicketCode = "T-0001",
            CounterId = _counterId,
            AreaId = _areaId,
            ShiftId = _shiftId,
            TableId = _tableId,
            TableCode = "T01",
            GuestCount = 4,
            WaiterName = "Nguyen Van A",
            Subtotal = 130000m,
            DiscountAmount = 6500m,
            DiscountPercent = 5m,
            ServiceChargeAmount = 6500m,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 10m,
            VatAmount = 10530m,
            TotalAmount = 140530m,
            RoundingAdjustment = 0m,
            PaidAmount = 140530m,
            RefundAmount = 0m,
            ChangeAmount = 9470m,
            OpenedAt = BaseTime,
            ClosedAt = BaseTime,
            CreatedAt = BaseTime
        };
        invoice.Lines.Add(new TicketInvoiceLine
        {
            ItemId = _itemId,
            ItemCode = "BIA01",
            ItemName = "SNAPSHOT NAME",
            UomCode = "cai",
            UomName = "Cai",
            UnitPrice = 65000m,
            ChoicePricePerUnit = 0m,
            Quantity = 2m,
            VatPercent = 8m,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 10m,
            LineDiscountPercent = 5m,
            TicketDiscountPercent = 0m,
            LineSubtotal = 130000m,
            TotalDiscount = 6500m,
            ServiceChargeAmount = 6500m,
            VatItemAmount = 9880m,
            VatScAmount = 650m,
            VatAmount = 10530m,
            TotalAmount = 140530m,
            DisplayOrder = 1,
            CreatedAt = BaseTime
        });
        _ctx.Add(invoice);
        await _ctx.SaveChangesAsync();

        // Khách đưa 150,000 cho hoá đơn 140,530 → thối 9,470.
        int cashId = await SeedPaymentMethodAsync("CASH", "Tiền mặt");
        await SeedTenderAsync(cashId, tendered: 150000m, change: 9470m);

        var handler = new GetPrintData.Handler(_ctx);

        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        GetPrintData.Response payload = result.Value;

        payload.Ticket!.Code.Should().Be("T-0001");
        payload.Ticket.TableCode.Should().Be("T01");
        payload.Ticket.AreaName.Should().NotBeNullOrEmpty();
        payload.Ticket.TotalAmount.Should().Be(140530m);
        payload.Ticket.TenderedAmount.Should().Be(150000m);
        payload.Ticket.ChangeAmount.Should().Be(9470m);
        payload.Ticket.RefundedAmount.Should().Be(0m);

        // One netted line per method, adding up to the bill total.
        payload.Payments.Should().ContainSingle();
        payload.Payments!.Single().MethodName.Should().Be("Tiền mặt");
        payload.Payments!.Single().Amount.Should().Be(140530m);

        payload.Items.Should().HaveCount(2);
        GetPrintData.ItemLine finalLine = payload.Items![0];
        finalLine.ItemName.Should().Be("SNAPSHOT NAME");
        finalLine.UnitPrice.Should().Be(65000m);
        finalLine.DiscountAmount.Should().Be(6500m);
        finalLine.LineDiscountPercent.Should().Be(5m);
        finalLine.TicketDiscountPercent.Should().Be(0m);
        finalLine.VatPercent.Should().Be(8m);
        finalLine.VatAmount.Should().Be(9880m);
        finalLine.TotalAmount.Should().Be(133380m);

        GetPrintData.ItemLine serviceCharge = payload.Items[1];
        serviceCharge.ItemName.Should().Be("Phí phục vụ");
        serviceCharge.UnitPrice.Should().Be(6500m);
        serviceCharge.VatPercent.Should().Be(10m);
        serviceCharge.VatAmount.Should().Be(650m);
        serviceCharge.TotalAmount.Should().Be(7150m);
        payload.Items.Sum(x => x.TotalAmount).Should().Be(payload.Ticket.TotalAmount);
    }

    [Fact]
    public async Task KetThuc_separates_a_post_payment_refund_from_change()
    {
        // Bill 6,000,000 settled in full in cash, then a 5,000,000 discount is applied and the
        // cashier hands the difference back. Ticket.ChangeAmount would call all 5,000,000 "tiền
        // thối" on a 1,000,000 bill; the receipt must call it a refund instead.
        await SeedInvoiceAsync(totalAmount: 1_000_000m, paidAmount: 1_000_000m,
            aggregateChangeAmount: 5_000_000m);

        int cashId = await SeedPaymentMethodAsync("CASH", "Tiền mặt");
        await SeedTenderAsync(cashId, tendered: 6_000_000m, change: 0m);
        await SeedStandaloneRefundAsync(cashId, amount: 5_000_000m);

        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        GetPrintData.TicketInfo ticket = result.Value.Ticket!;

        ticket.TotalAmount.Should().Be(1_000_000m);
        ticket.TenderedAmount.Should().Be(6_000_000m);
        ticket.ChangeAmount.Should().Be(0m);
        ticket.RefundedAmount.Should().Be(5_000_000m);

        result.Value.Payments.Should().ContainSingle();
        result.Value.Payments!.Single().Amount.Should().Be(1_000_000m);
    }

    [Fact]
    public async Task KetThuc_nets_each_method_so_the_payment_block_matches_the_total()
    {
        // QR 200,000 + khách đưa tiền mặt 300,000, thối 50,000, cho hoá đơn 450,000.
        await SeedInvoiceAsync(totalAmount: 450_000m, paidAmount: 450_000m,
            aggregateChangeAmount: 50_000m);

        int qrId = await SeedPaymentMethodAsync("QR", "QR SePay");
        int cashId = await SeedPaymentMethodAsync("CASH", "Tiền mặt");
        await SeedTenderAsync(qrId, tendered: 200_000m, change: 0m);
        await SeedTenderAsync(cashId, tendered: 300_000m, change: 50_000m);

        var handler = new GetPrintData.Handler(_ctx);
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        GetPrintData.TicketInfo ticket = result.Value.Ticket!;

        ticket.TenderedAmount.Should().Be(500_000m);
        ticket.ChangeAmount.Should().Be(50_000m);
        ticket.RefundedAmount.Should().Be(0m);

        // No negative line, and the block sums to TỔNG CỘNG.
        result.Value.Payments.Should().HaveCount(2);
        result.Value.Payments!.Should().AllSatisfy(line => line.Amount.Should().BePositive());
        result.Value.Payments!.Sum(line => line.Amount).Should().Be(450_000m);
        result.Value.Payments!.Select(line => line.MethodName)
            .Should().ContainInOrder("QR SePay", "Tiền mặt");
    }

    // ─────────── Payment fixtures ───────────

    private DateTime _paymentClock = BaseTime;

    private async Task<int> SeedPaymentMethodAsync(string code, string name)
    {
        var method = new PaymentMethod
        {
            Code = code, Name = name, DisplayOrder = 1, IsActive = true,
            CreatedAt = BaseTime, UpdatedAt = BaseTime
        };
        _ctx.PaymentMethods.Add(method);
        await _ctx.SaveChangesAsync();
        return method.Id;
    }

    /// <summary>A tender row plus, when change was given, the child row that hangs off it.</summary>
    private async Task SeedTenderAsync(int methodId, decimal tendered, decimal change)
    {
        _paymentClock = _paymentClock.AddMinutes(1);
        var tender = NewPayment(methodId, tendered);
        _ctx.TicketPaymentDetails.Add(tender);

        if (change > 0m)
        {
            TicketPaymentDetail back = NewPayment(methodId, -change);
            back.Notes = "Tiền thối lại cho khách";
            back.ParentPaymentDetail = tender;
            _ctx.TicketPaymentDetails.Add(back);
        }

        await _ctx.SaveChangesAsync();
    }

    /// <summary>A refund issued on its own — no parent tender row, the isRefund branch.</summary>
    private async Task SeedStandaloneRefundAsync(int methodId, decimal amount)
    {
        _paymentClock = _paymentClock.AddMinutes(1);
        _ctx.TicketPaymentDetails.Add(NewPayment(methodId, -amount));
        await _ctx.SaveChangesAsync();
    }

    private TicketPaymentDetail NewPayment(int methodId, decimal amount) => new()
    {
        TicketId = _ticketId,
        PaymentMethodId = methodId,
        Amount = amount,
        Status = TicketPaymentStatus.Success,
        ProcessedAt = _paymentClock,
        ProcessedByStaffId = _staffId,
        CreatedAt = _paymentClock,
        UpdatedAt = _paymentClock
    };

    private async Task SeedInvoiceAsync(
        decimal totalAmount, decimal paidAmount, decimal aggregateChangeAmount)
    {
        var invoice = new TicketInvoice
        {
            TicketId = _ticketId,
            TicketCode = "T-0001",
            CounterId = _counterId,
            AreaId = _areaId,
            ShiftId = _shiftId,
            TableId = _tableId,
            TableCode = "T01",
            GuestCount = 4,
            Subtotal = totalAmount,
            TotalAmount = totalAmount,
            PaidAmount = paidAmount,
            RefundAmount = 0m,
            ChangeAmount = aggregateChangeAmount,
            OpenedAt = BaseTime,
            ClosedAt = BaseTime,
            CreatedAt = BaseTime
        };
        invoice.Lines.Add(new TicketInvoiceLine
        {
            ItemId = _itemId,
            ItemCode = "BIA01",
            ItemName = "Bia Saigon",
            UomCode = "cai",
            UomName = "Cai",
            UnitPrice = totalAmount,
            Quantity = 1m,
            LineSubtotal = totalAmount,
            TotalAmount = totalAmount,
            DisplayOrder = 1,
            CreatedAt = BaseTime
        });
        _ctx.Add(invoice);
        await _ctx.SaveChangesAsync();
    }

    // ─────────── Entity not found ───────────

    [Fact]
    public async Task EntityNotFound_returns_404()
    {
        var handler = new GetPrintData.Handler(_ctx);

        // Non-existent ticket
        var result = await handler.Handle(
            new GetPrintData.Query(PrintType.TamTinh, PrintEntityType.Ticket, 99999),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(PrintJobErrors.EntityNotFound.Code);

        // Non-existent order item
        var result2 = await handler.Handle(
            new GetPrintData.Query(PrintType.Bep, PrintEntityType.OrderItem, 99999),
            CancellationToken.None);

        result2.IsFailure.Should().BeTrue();
        result2.Error.Code.Should().Be(PrintJobErrors.EntityNotFound.Code);
    }
}
