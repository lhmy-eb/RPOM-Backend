using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.AcquireTableLock;
using Rpom.Application.Cashier.AddCartItem;
using Rpom.Application.Cashier.AddRefundLine;
using Rpom.Application.Cashier.CancelOrderItem;
using Rpom.Application.Cashier.CancelTicket;
using Rpom.Application.Cashier.MarkDoneOrderItem;
using Rpom.Application.Cashier.MarkReadyOrderItem;
using Rpom.Application.Cashier.OpenTicket;
using Rpom.Application.Cashier.SendOrder;
using Rpom.Application.Cashier.StartCookOrderItem;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Inventory;
using Rpom.Infrastructure.Pricing;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class PricingIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _tableId, _shiftId;
    private int _managerId, _reasonActiveId, _reasonInactiveId;
    private int _phoId, _biaId, _cocaId, _traDaId, _caPheId;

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

    [Fact]
    public async Task VatExcludedItem_HasCorrectPricing()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        var add = await AddItem(ticket, _phoId, 2);
        add.IsSuccess.Should().BeTrue();
        add.Value.LineTotal.Should().Be(108_000m);
    }

    [Fact]
    public async Task VatIncludedItem_HasCorrectPricing()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        var add = await AddItem(ticket, _traDaId, 1);
        add.IsSuccess.Should().BeTrue();
        add.Value.LineTotal.Should().Be(5_000m);
    }

    [Fact]
    public async Task VatIncludedItem_MixedWithExcluded_SendOrder_TotalsMatch()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await AddItem(ticket, _traDaId, 1);
        var send = await Send(ticket);
        // Pho: 2x50000=100000 +8%VAT=8000=108000; TraDa: 5000; Total=113000
        send.Value.TotalAmount.Should().Be(113_000m);
    }

    [Fact]
    public async Task DiscountPercent_AutoApply_BillAboveThreshold()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        for (int i = 0; i < 6; i++) await AddItem(ticket, _phoId, 1);
        var send = await Send(ticket);
        // Subtotal=300000, Discount 10%=30000, Taxable=270000, VAT 8%=21600, Total=291600
        send.Value.TotalAmount.Should().Be(291_600m);
    }

    [Fact]
    public async Task AutoApply_PicksLargerPercentDiscountOverFixedAmount()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        for (int i = 0; i < 20; i++) await AddItem(ticket, _phoId, 1);
        var send = await Send(ticket);
        // GIAM10's 15% = 150,000, which is better than GIAM100's fixed 100,000.
        send.Value.TotalAmount.Should().Be(918_000m);

        var applied = await _ctx.Tickets.AsNoTracking()
            .Where(t => t.Id == ticket)
            .Select(t => new { t.DiscountAmount, PolicyCode = t.DiscountPolicy!.Code })
            .FirstAsync();
        applied.PolicyCode.Should().Be("GIAM10");
        applied.DiscountAmount.Should().Be(150_000m);
    }

    [Fact]
    public async Task AutoApply_ChoosesHighestEffectiveAmountAcrossTicketAndItemPolicies()
    {
        var now = DateTime.UtcNow;
        var itemPolicy = new DiscountPolicy
        {
            Code = "ITEM20",
            Name = "Pho giam 20%",
            DiscountType = DiscountType.QuantityItem,
            IsAutoApply = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        itemPolicy.Conditions.Add(new DiscountPolicyCondition
        {
            DiscountPolicy = itemPolicy,
            ItemId = _phoId,
            QuantityThreshold = 1m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 20m,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        });
        _ctx.DiscountPolicies.Add(itemPolicy);
        await _ctx.SaveChangesAsync();

        await AcquireLock();
        var ticket = await OpenTicket();
        for (int i = 0; i < 20; i++) await AddItem(ticket, _phoId, 1);
        await Send(ticket);

        var applied = await _ctx.Tickets.AsNoTracking()
            .Where(t => t.Id == ticket)
            .Select(t => new { t.DiscountAmount, t.TotalAmount, PolicyCode = t.DiscountPolicy!.Code })
            .FirstAsync();
        applied.PolicyCode.Should().Be("ITEM20");
        applied.DiscountAmount.Should().Be(200_000m);
        applied.TotalAmount.Should().Be(864_000m);
    }

    [Fact]
    public async Task AutoApply_UsesMatchedItemSubtotalWhenComparingTicketAndItemPolicies()
    {
        var now = DateTime.UtcNow;
        var itemPolicy = new DiscountPolicy
        {
            Code = "PHO20",
            Name = "Pho giam 20%",
            DiscountType = DiscountType.QuantityItem,
            IsAutoApply = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        itemPolicy.Conditions.Add(new DiscountPolicyCondition
        {
            DiscountPolicy = itemPolicy,
            ItemId = _phoId,
            QuantityThreshold = 1m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 20m,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        });
        _ctx.DiscountPolicies.Add(itemPolicy);
        await _ctx.SaveChangesAsync();

        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 10m);  // 500,000; PHO20 reduces 100,000.
        await AddItem(ticket, _cocaId, 34m); // +510,000; GIAM10's 15% reduces 151,500.
        await Send(ticket);

        var applied = await _ctx.Tickets.AsNoTracking()
            .Where(t => t.Id == ticket)
            .Select(t => new { t.DiscountAmount, PolicyCode = t.DiscountPolicy!.Code })
            .FirstAsync();
        applied.PolicyCode.Should().Be("GIAM10");
        applied.DiscountAmount.Should().Be(151_500m);
    }

    [Fact]
    public async Task FixedDiscount_ReDerivesPercent_KeepsAmountAsBillGrows()
    {
        await DisablePolicyAsync("GIAM10");
        await AcquireLock();
        var ticket = await OpenTicket();
        for (int i = 0; i < 20; i++) await AddItem(ticket, _phoId, 1);   // 20 * 50k = 1,000,000
        var send = await Send(ticket);
        send.Value.TotalAmount.Should().BeApproximately(972_000m, 1m);

        for (int i = 0; i < 4; i++) await AddItem(ticket, _phoId, 1);
        await Send(ticket);
        var t = await _ctx.Tickets.AsNoTracking().FirstAsync(x => x.Id == ticket);
        t.DiscountAmount.Should().BeApproximately(100_000m, 1m);
    }

    [Fact]
    public async Task FixedDiscount_RemovedWhenSubtotalDropsBelowThreshold()
    {
        await DisablePolicyAsync("GIAM10");
        await AcquireLock();
        var ticket = await OpenTicket();
        for (int i = 0; i < 20; i++) await AddItem(ticket, _phoId, 1);   // 1,000,000
        await Send(ticket);

        var item = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket && o.Status == OrderItemStatus.Pending);
        await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(item.Id)]), CancellationToken.None);

        var t = await _ctx.Tickets.AsNoTracking().FirstAsync(x => x.Id == ticket);
        t.DiscountAmount.Should().Be(0m);
        t.DiscountPolicyId.Should().BeNull();
    }

    [Fact]
    public async Task CancelOrderItem_RecomputesTicket()
    {
        await AcquireLock();
        var ticket = await OpenTicket();

        // Add 3 Pho items as distinct lines (distinct notes prevent the note-free merge) to get
        // 3 OrderItems. Notes don't affect price.
        await AddItem(ticket, _phoId, 1, "bàn 1");
        await AddItem(ticket, _phoId, 1, "bàn 2");
        await AddItem(ticket, _phoId, 1, "bàn 3");
        var send = await Send(ticket);
        // 3 * 50000 = 150000 + 8% VAT = 162000
        send.Value.TotalAmount.Should().Be(162_000m);

        var items = await _ctx.OrderItems
            .Where(oi => oi.TicketId == ticket && oi.Status == OrderItemStatus.Pending)
            .ToListAsync();
        items.Count.Should().Be(3);

        // Cancel 1 item.
        var cancel = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(items[0].Id)]), CancellationToken.None);
        cancel.IsSuccess.Should().BeTrue();

        // Remaining 2 items: 100000 + 8% VAT = 108000
        var final = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket);
        final.TotalAmount.Should().Be(108_000m);
    }

    [Fact] // ticket already settled, then the total moves down → the overpayment must surface
    public async Task TotalDropsBelowPaidAmount_SurfacesRefundDue_WithoutMovingMoney()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1, "bàn 1");
        await AddItem(ticket, _phoId, 1, "bàn 2");
        var send = await Send(ticket);
        send.Value.TotalAmount.Should().Be(108_000m);   // 2 * 50000 + 8% VAT

        // Customer settles in full, ticket stays OPEN.
        var settled = await _ctx.Tickets.FirstAsync(x => x.Id == ticket);
        settled.PaidAmount = 108_000m;
        await _ctx.SaveChangesAsync();

        // Something afterwards drops the total below what was already paid — here a cancelled
        // dish; a discount attaching later lands on the same recompute path.
        var item = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket && o.Status == OrderItemStatus.Pending);
        var cancel = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(item.Id)]), CancellationToken.None);
        cancel.IsSuccess.Should().BeTrue();

        var t = await _ctx.Tickets.AsNoTracking().FirstAsync(x => x.Id == ticket);
        t.TotalAmount.Should().Be(54_000m);
        t.PaidAmount.Should().Be(108_000m);    // untouched — recompute never settles anything
        t.RefundAmount.Should().Be(54_000m);   // the obligation the cashier now has to pay back
    }

    [Fact]
    public async Task CancelOrderItem_FullCancel_RecordsReasonActorAndTime()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1);
        await Send(ticket);
        var item = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket && o.Status == OrderItemStatus.Pending);

        var c = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(item.Id)]), CancellationToken.None);
        c.IsSuccess.Should().BeTrue();

        var cancelled = await _ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == item.Id);
        cancelled.Status.Should().Be(OrderItemStatus.Cancelled);
        cancelled.CancellationReasonId.Should().Be(_reasonActiveId);
        cancelled.CancelledByStaffId.Should().Be(_staffId);
        cancelled.CancelledAt.Should().NotBeNull();
    }

    [Fact]
    public async Task CancelOrderItem_PartialCancel_ShadowRowCarriesReason()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 3);
        await Send(ticket);
        var item = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket && o.Status == OrderItemStatus.Pending);

        var c = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(item.Id, 2m)]), CancellationToken.None);
        c.IsSuccess.Should().BeTrue();

        // Shadow CANCELLED row records the cancelled portion + reason/actor.
        var shadow = await _ctx.OrderItems.AsNoTracking()
            .FirstAsync(o => o.OriginalOrderItemId == item.Id && o.Status == OrderItemStatus.Cancelled);
        shadow.Quantity.Should().Be(2m);
        shadow.CancellationReasonId.Should().Be(_reasonActiveId);
        shadow.CancelledByStaffId.Should().Be(_staffId);
        shadow.CancelledAt.Should().NotBeNull();

        // Original line reduced and still running.
        var original = await _ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == item.Id);
        original.Quantity.Should().Be(1m);
        original.Status.Should().Be(OrderItemStatus.Pending);
    }

    [Fact]
    public async Task CancelOrderItem_InactiveReason_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1);
        await Send(ticket);
        var item = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket && o.Status == OrderItemStatus.Pending);

        var c = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonInactiveId, [new CancelOrderItem.CancelLine(item.Id)]), CancellationToken.None);
        c.IsSuccess.Should().BeFalse();
        c.Error.Code.Should().Be("OrderItem.InvalidCancellationReason");

        // Validation failure must not mutate the item.
        var still = await _ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == item.Id);
        still.Status.Should().Be(OrderItemStatus.Pending);
    }

    [Fact]
    public async Task CancelAllItems_OneByOne_BumpsParentOrderToDone()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1, "1");
        await AddItem(ticket, _phoId, 1, "2");
        await AddItem(ticket, _phoId, 1, "3");
        await Send(ticket);

        var items = await _ctx.OrderItems
            .Where(oi => oi.TicketId == ticket && oi.Status == OrderItemStatus.Pending)
            .ToListAsync();
        items.Count.Should().Be(3);
        long orderId = items[0].OrderId;

        // Cancel one at a time (separate handler calls, each its own SaveChanges).
        foreach (var it in items)
        {
            var c = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
                .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(it.Id)]), CancellationToken.None);
            c.IsSuccess.Should().BeTrue();
        }

        // All items terminal → parent order must roll up to DONE.
        var order = await _ctx.Orders.AsNoTracking().FirstAsync(o => o.Id == orderId);
        order.Status.Should().Be(OrderStatus.Done);
    }

    [Fact]
    public async Task CancelMultiOrderBatch_BumpsOnlyFullyCancelledOrder()
    {
        await AcquireLock();
        var ticket = await OpenTicket();

        // Order A: one item.
        await AddItem(ticket, _phoId, 1, "a1");
        await Send(ticket);
        // Order B: two items.
        await AddItem(ticket, _phoId, 1, "b1");
        await AddItem(ticket, _phoId, 1, "b2");
        await Send(ticket);

        var orders = await _ctx.Orders.AsNoTracking()
            .Where(o => o.TicketId == ticket && o.Status != OrderStatus.Draft)
            .OrderBy(o => o.OrderNumber).ToListAsync();
        orders.Count.Should().Be(2);
        long orderA = orders[0].Id, orderB = orders[1].Id;

        var itemA = await _ctx.OrderItems.AsNoTracking().FirstAsync(oi => oi.OrderId == orderA);
        var itemsB = await _ctx.OrderItems.AsNoTracking().Where(oi => oi.OrderId == orderB).OrderBy(oi => oi.Id).ToListAsync();

        // One batch: cancel all of A + only the first item of B.
        var c = await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(itemA.Id), new CancelOrderItem.CancelLine(itemsB[0].Id)]), CancellationToken.None);
        c.IsSuccess.Should().BeTrue();

        var a = await _ctx.Orders.AsNoTracking().FirstAsync(o => o.Id == orderA);
        var b = await _ctx.Orders.AsNoTracking().FirstAsync(o => o.Id == orderB);
        a.Status.Should().Be(OrderStatus.Done);   // all its items cancelled
        b.Status.Should().Be(OrderStatus.Sent);   // still has one PENDING item
    }

    [Fact]
    public async Task MarkDoneAllItems_OneByOne_BumpsParentOrderToDone()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1, "1");
        await AddItem(ticket, _phoId, 1, "2");
        await Send(ticket);

        var items = await _ctx.OrderItems
            .Where(oi => oi.TicketId == ticket && oi.Status == OrderItemStatus.Pending)
            .ToListAsync();
        items.Count.Should().Be(2);
        long orderId = items[0].OrderId;
        var ids = items.Select(i => i.Id).ToList();

        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, ids), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, ids), CancellationToken.None);

        // Mark done one at a time.
        foreach (var id in ids)
        {
            var d = await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
                .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { id }), CancellationToken.None);
            d.IsSuccess.Should().BeTrue();
        }

        var order = await _ctx.Orders.AsNoTracking().FirstAsync(o => o.Id == orderId);
        order.Status.Should().Be(OrderStatus.Done);
    }

    [Fact]
    public async Task PartialSend_KeptItemsInNewDraft()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        var a = await AddItem(ticket, _phoId, 2);
        var b = await AddItem(ticket, _cocaId, 1);

        var send = await new SendOrder.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), StockGate(), Version(), Substitute.For<IPrintJobEnqueuer>())
            .Handle(new SendOrder.Command(ticket, new List<long> { a.Value.CartItemId }), CancellationToken.None);
        send.IsSuccess.Should().BeTrue();

        var cart = await _ctx.CartItems.CountAsync(ci =>
            _ctx.Orders.Any(o => o.Id == ci.OrderId && o.TicketId == ticket && o.Status == OrderStatus.Draft));
        cart.Should().Be(1);
    }

    // ─── Cancel Ticket ──────────────────────────────────────────────────────

    [Fact]
    public async Task CancelEmptyTicket_SetsCancelledReleasesLockAndAudits()
    {
        await AcquireLock();
        var ticket = await OpenTicket();

        var r = await CancelTicketCall(ticket, _managerId, _reasonActiveId, "mo nham");
        r.IsSuccess.Should().BeTrue();
        r.Value.Status.Should().Be(TicketStatus.Cancelled);

        var t = await _ctx.Tickets.AsNoTracking().FirstAsync(x => x.Id == ticket);
        t.Status.Should().Be(TicketStatus.Cancelled);
        t.CancelledAt.Should().NotBeNull();
        t.CancellationReasonId.Should().Be(_reasonActiveId);
        t.ManagerStaffId.Should().Be(_managerId);

        (await _ctx.TableLocks.AnyAsync(l => l.TableId == _tableId)).Should().BeFalse();
        (await _ctx.AuditLogs.AnyAsync(a =>
            a.EntityType == nameof(Ticket) && a.EntityId == ticket && a.Action == "CANCEL")).Should().BeTrue();
    }

    [Fact]
    public async Task CancelTicket_WithActiveOrderItem_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1);
        await Send(ticket);

        var r = await CancelTicketCall(ticket, _managerId, _reasonActiveId, null);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("Ticket.HasActiveItems");

        (await _ctx.Tickets.AsNoTracking().FirstAsync(x => x.Id == ticket)).Status.Should().Be(TicketStatus.Open);
    }

    [Fact]
    public async Task CancelTicket_AfterAllItemsCancelled_Succeeds()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1);
        await Send(ticket);
        var item = await _ctx.OrderItems.FirstAsync(oi => oi.TicketId == ticket);
        await new CancelOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new CancelOrderItem.Command(ticket, _reasonActiveId, [new CancelOrderItem.CancelLine(item.Id)]), CancellationToken.None);

        var r = await CancelTicketCall(ticket, _managerId, _reasonActiveId, null);
        r.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task CancelTicket_WithPendingPayment_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddPayment(ticket, TicketPaymentStatus.Pending);

        var r = await CancelTicketCall(ticket, _managerId, _reasonActiveId, null);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("Ticket.HasPendingPayment");
    }

    [Fact]
    public async Task CancelTicket_WithSuccessPayment_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddPayment(ticket, TicketPaymentStatus.Success);

        var r = await CancelTicketCall(ticket, _managerId, _reasonActiveId, null);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("Ticket.HasSuccessfulPayment");
    }

    [Fact]
    public async Task CancelTicket_DropsDraftCart()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1);   // stays in DRAFT cart (not sent)

        var r = await CancelTicketCall(ticket, _managerId, _reasonActiveId, null);
        r.IsSuccess.Should().BeTrue();

        var draftOrderIds = await _ctx.Orders.AsNoTracking()
            .Where(o => o.TicketId == ticket && o.Status == OrderStatus.Draft).Select(o => o.Id).ToListAsync();
        (await _ctx.CartItems.AnyAsync(c => draftOrderIds.Contains(c.OrderId))).Should().BeFalse();
    }

    [Fact]
    public async Task CancelTicket_NonManager_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();

        // _staffId is the cashier (role CASHIER), not a manager.
        var r = await CancelTicketCall(ticket, _staffId, _reasonActiveId, null);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("Ticket.InvalidManager");
    }

    [Fact]
    public async Task CancelTicket_InactiveReason_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();

        var r = await CancelTicketCall(ticket, _managerId, _reasonInactiveId, null);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("Ticket.InvalidCancellationReason");
    }

    private Task<Result<CancelTicket.Response>> CancelTicketCall(long ticketId, int managerId, int reasonId, string? note)
    {
        return new CancelTicket.Handler(_ctx, Staff(), Clock(), Guard(), Version(), TicketTableTestDoubles.RowLock(_ctx))
            .Handle(new CancelTicket.Command(ticketId, managerId, reasonId, note), CancellationToken.None);
    }

    private async Task AddPayment(long ticketId, string status)
    {
        var pm = await _ctx.PaymentMethods.FirstOrDefaultAsync();
        if (pm is null)
        {
            pm = new PaymentMethod { Code = "CASH", Name = "Tien mat", DisplayOrder = 1, IsActive = true, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
            _ctx.PaymentMethods.Add(pm);
            await _ctx.SaveChangesAsync();
        }
        _ctx.TicketPaymentDetails.Add(new TicketPaymentDetail
        {
            TicketId = ticketId, PaymentMethodId = pm.Id, Amount = 10_000m, Status = status,
            ProcessedByStaffId = _staffId, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        await _ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task AddCartItem_DoesNotMergeIntoRefundLine()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        // Refund 1 (negative draft line for pho, note-free) — original must be DONE.
        await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, null), CancellationToken.None);

        // Add 1 more pho normally (note-free) — must be a SEPARATE positive line, not merged into the refund line.
        await AddItem(ticket, _phoId, 1);

        var draftOrderId = await _ctx.Orders.Where(o => o.TicketId == ticket && o.Status == OrderStatus.Draft)
            .Select(o => o.Id).FirstAsync();
        var phoLines = await _ctx.CartItems.AsNoTracking()
            .Where(c => c.OrderId == draftOrderId && c.ItemId == _phoId).ToListAsync();
        phoLines.Count.Should().Be(2);
        phoLines.Should().Contain(c => c.Quantity == -1m);
        phoLines.Should().Contain(c => c.Quantity == 1m && c.OriginalOrderItemId == null);
    }

    // ─── Helpers ────────────────────────────────────────────────────────────

    private async Task AcquireLock()
    {
        var r = await new AcquireTableLock.Handler(_ctx, Staff(), Clock(), Version(), Config(),
                TicketTableTestDoubles.QuickServiceMode(), Guard())
            .Handle(new AcquireTableLock.Command(_tableId), CancellationToken.None);
        r.IsSuccess.Should().BeTrue();
    }

    private async Task<long> OpenTicket()
    {
        var r = await new OpenTicket.Handler(_ctx, Staff(), Clock(), Guard(), Version(),
                TicketTableTestDoubles.QuickServiceMode(), TicketTableTestDoubles.RowLock(_ctx), TicketTableTestDoubles.AllowHold())
            .Handle(new OpenTicket.Command(_tableId, 2, null), CancellationToken.None);
        r.IsSuccess.Should().BeTrue();
        return r.Value.TicketId;
    }

    private Task<Result<AddCartItem.Response>> AddItem(long ticketId, int itemId, decimal qty, string? notes = null)
    {
        return new AddCartItem.Handler(_ctx, Staff(), Clock(), Guard(), PriceResolver(), Rc(), Cart(), Version())
            .Handle(new AddCartItem.Command(ticketId, itemId, qty, notes, []), CancellationToken.None);
    }

    private Task<Result<SendOrder.Response>> Send(long ticketId)
    {
        return new SendOrder.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), StockGate(), Version(), Substitute.For<IPrintJobEnqueuer>())
            .Handle(new SendOrder.Command(ticketId, null), CancellationToken.None);
    }

    private async Task DisablePolicyAsync(string code)
    {
        var policy = await _ctx.DiscountPolicies.SingleAsync(p => p.Code == code);
        policy.IsActive = false;
        await _ctx.SaveChangesAsync();
    }

    [Fact]
    public async Task AddRefundLine_CreatesNegativeDraftCartLine_LinkedToOriginal()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 3);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var r = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, "vỡ"), CancellationToken.None);
        r.IsSuccess.Should().BeTrue();

        var draft = await _ctx.CartItems.AsNoTracking().FirstAsync(c => c.OriginalOrderItemId == original.Id);
        draft.Quantity.Should().Be(-1m);
        draft.ItemId.Should().Be(original.ItemId);
        draft.UnitPrice.Should().Be(original.UnitPrice);
        draft.CancellationReasonId.Should().Be(_reasonActiveId);
    }

    [Fact]
    public async Task AddRefundLine_TwoServiceChargeRefundsKeepDraftPreviewStable()
    {
        Area area = await _ctx.Areas.SingleAsync();
        area.ServiceChargePercent = 5m;
        area.ServiceChargeVatPercent = 8m;
        List<PriceEntry> prices = await _ctx.PriceEntries
            .Where(x => x.ItemId == _phoId || x.ItemId == _biaId)
            .ToListAsync();
        prices.ForEach(x => x.Price = 100m);
        await _ctx.SaveChangesAsync();

        await AcquireLock();
        long ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 1m);
        await AddItem(ticket, _biaId, 1m);
        (await Send(ticket)).IsSuccess.Should().BeTrue();

        List<OrderItem> originals = await _ctx.OrderItems
            .Where(x => x.TicketId == ticket)
            .OrderBy(x => x.Id)
            .ToListAsync();
        List<long> originalIds = originals.Select(x => x.Id).ToList();
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, originalIds), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, originalIds), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, originalIds), CancellationToken.None);

        Result<AddRefundLine.Response> first =
            await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
                .Handle(new AddRefundLine.Command(
                    ticket, originals[0].Id, 1m, _reasonActiveId, null), CancellationToken.None);
        Result<AddRefundLine.Response> second =
            await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
                .Handle(new AddRefundLine.Command(
                    ticket, originals[1].Id, 1m, _reasonActiveId, null), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        List<CartItem> refunds = await _ctx.CartItems.AsNoTracking()
            .Where(x => x.OrderId == first.Value.OrderId)
            .OrderBy(x => x.Id)
            .ToListAsync();
        refunds.Should().HaveCount(2).And.OnlyContain(x => x.Quantity == -1m);
        refunds.Sum(x => x.ServiceChargeAmount).Should().Be(-10m);
        refunds.Sum(x => x.VatScAmount).Should().Be(-0.8m);
    }

    [Fact]
    public async Task AddRefundLine_PendingOriginal_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket); // PENDING

        var r = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, null), CancellationToken.None);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("OrderItem.NotRefundable");
    }

    [Fact]
    public async Task AddRefundLine_ExceedsRemaining_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var r = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 3, _reasonActiveId, null), CancellationToken.None);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("OrderItem.RefundQuantityExceeded");
    }

    [Fact]
    public async Task AddRefundLine_InactiveReason_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var r = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonInactiveId, null), CancellationToken.None);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("Ticket.InvalidCancellationReason");
    }

    [Fact]
    public async Task AddRefundLine_ProcessingOriginal_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var r = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, null), CancellationToken.None);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("OrderItem.NotRefundable");
    }

    [Fact]
    public async Task AddRefundLine_ReadyOriginal_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 2);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var r = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, null), CancellationToken.None);
        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("OrderItem.NotRefundable");
    }

    [Fact]
    public async Task AddRefundLine_ExistingDraft_MergesQuantityKeepsOriginalReason()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 3);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var otherReason = new CancellationReason
        {
            Code = "OTHER", Name = "Ly do khac", DisplayOrder = 3, IsActive = true,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        _ctx.CancellationReasons.Add(otherReason);
        await _ctx.SaveChangesAsync();

        var first = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, "vỡ"), CancellationToken.None);
        first.IsSuccess.Should().BeTrue();
        first.Value.Quantity.Should().Be(-1m);

        // Second call for the SAME original, different reason/note — must merge into the same row.
        var second = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, otherReason.Id, "khác"), CancellationToken.None);
        second.IsSuccess.Should().BeTrue();
        second.Value.CartItemId.Should().Be(first.Value.CartItemId);
        second.Value.Quantity.Should().Be(-2m); // merged total, not just the delta

        var draftLines = await _ctx.CartItems.AsNoTracking()
            .Where(c => c.OriginalOrderItemId == original.Id).ToListAsync();
        draftLines.Should().ContainSingle(); // no second row created
        draftLines[0].Quantity.Should().Be(-2m);
        draftLines[0].CancellationReasonId.Should().Be(_reasonActiveId); // kept from first creation
        draftLines[0].CancellationNote.Should().Be("vỡ");                // kept from first creation
    }

    [Fact]
    public async Task AddRefundLine_ExistingDraft_ExceedsRemaining_Fails()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 3);
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        var first = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 2, _reasonActiveId, null), CancellationToken.None);
        first.IsSuccess.Should().BeTrue();

        // Only 1 left (3 - 2), requesting 2 more must fail — and the existing draft must stay untouched.
        var second = await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 2, _reasonActiveId, null), CancellationToken.None);
        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("OrderItem.RefundQuantityExceeded");

        var draft = await _ctx.CartItems.AsNoTracking().SingleAsync(c => c.OriginalOrderItemId == original.Id);
        draft.Quantity.Should().Be(-2m);
    }

    [Fact]
    public async Task SendOrder_MaterializesRefundLine_LinkedAndAudited_CreditsBill()
    {
        await AcquireLock();
        var ticket = await OpenTicket();
        await AddItem(ticket, _phoId, 3);            // 3 pho = 150,000
        await Send(ticket);
        var original = await _ctx.OrderItems.FirstAsync(o => o.TicketId == ticket);
        await new StartCookOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Stock())
            .Handle(new StartCookOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkReadyOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version())
            .Handle(new MarkReadyOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);
        await new MarkDoneOrderItem.Handler(_ctx, Staff(), Clock(), Guard(), Version(), Config())
            .Handle(new MarkDoneOrderItem.Command(ticket, new List<long> { original.Id }), CancellationToken.None);

        await new AddRefundLine.Handler(_ctx, Staff(), Clock(), Guard(), Cart(), Version())
            .Handle(new AddRefundLine.Command(ticket, original.Id, 1, _reasonActiveId, "vỡ"), CancellationToken.None);
        await Send(ticket);   // materialize the refund line

        var refundRow = await _ctx.OrderItems.AsNoTracking().FirstAsync(o => o.OriginalOrderItemId == original.Id);
        refundRow.Quantity.Should().Be(-1m);
        refundRow.Status.Should().Be(OrderItemStatus.Pending);
        refundRow.CancellationReasonId.Should().Be(_reasonActiveId);

        // Keyed to the Ticket, not the OrderItem: GetTicketAuditLog only reads
        // (EntityType == "Ticket" && EntityId == ticketId), so that is where a refund has to land
        // to appear in the ticket's history. The original line is named in the Summary instead.
        (await _ctx.AuditLogs.AnyAsync(a =>
            a.EntityType == nameof(Ticket) && a.EntityId == ticket && a.Action == "REFUND"))
            .Should().BeTrue();

        // Bill: net 2 pho = 100,000 + 8% VAT = 108,000.
        var t = await _ctx.Tickets.AsNoTracking().FirstAsync(x => x.Id == ticket);
        t.TotalAmount.Should().Be(108_000m);

        // Documents consume TicketItemSum, not the raw negative refund OrderItem.
        // The original 3 and refund -1 are netted into one positive quantity bucket.
        TicketItemSum sum = await _ctx.TicketItemSums.AsNoTracking().SingleAsync(x => x.TicketId == ticket);
        sum.TotalQuantity.Should().Be(2m);
    }

    private ICurrentStaff Staff() => CreateStaff.Staff(_staffId);
    private IDateTimeProvider Clock() => CreateStaff.Clock();
    private ITableOperationGuard Guard() => new TableOperationGuard(_ctx, Clock(), Config());
    private IVersionService Version() => Substitute.For<IVersionService>();
    private IStockMovementService Stock() => Substitute.For<IStockMovementService>();
    private IStockAvailabilityService StockAvail() =>
        new StockAvailabilityService(
            _ctx, new UomConverter(_ctx));

    private static IStockAvailabilityService StockGate()
    {
        // These tests predate the low-stock gate and do not exercise it — report no shortages.
        var stock = Substitute.For<IStockAvailabilityService>();
        stock.CheckCartAsync(Arg.Any<IReadOnlyList<long>>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<CartShortage>());
        return stock;
    }

    // Null config → typed accessors fall back to defaults (TTL = 60s).
    private IConfigValueService Config()
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return c;
    }
    private IRoundingConfig Rc() => CreateStaff.RoundingConfig();
    private ITicketRecomputeService TicketRecompute() => new TicketRecomputeService(_ctx, Rc(), Clock());
    private ICartRecomputeService Cart() => new CartRecomputeService(_ctx, Rc(), Clock());
    private IMenuPriceResolver PriceResolver() => new MenuPriceResolver(_ctx);

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngan", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var mgrRole = new Role { Code = "MANAGER", Name = "Manager", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var manager = new StaffAccount { Username = "m", PasswordHash = "x", FullName = "Quan ly", Role = mgrRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var reasonActive = new CancellationReason { Code = "CUS_CHANGE_MIND", Name = "Khach doi y", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var reasonInactive = new CancellationReason { Code = "OLD", Name = "Ly do cu", DisplayOrder = 2, IsActive = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 0m, ServiceChargeVatPercent = 0m, CreatedAt = now, UpdatedAt = now };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S1", Name = "Sang", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        var drawer = new CashDrawerSession { Counter = counter, Shift = shift, OpenedByStaffAccountId = 0, Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now };

        var uomPhan = new Uom { Code = "phan", Name = "Phan", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var uomLon = new Uom { Code = "lon", Name = "Lon", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var uomLy = new Uom { Code = "ly", Name = "Ly", IsActive = true, CreatedAt = now, UpdatedAt = now };

        var pho = new Item { Code = "PHO", Name = "Pho", BaseUom = uomPhan, VatPercent = 8m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var bia = new Item { Code = "BIA", Name = "Bia", BaseUom = uomLon, VatPercent = 10m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var coca = new Item { Code = "COCA", Name = "Coca", BaseUom = uomLon, VatPercent = 10m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var traDa = new Item { Code = "TRADA", Name = "Tra da", BaseUom = uomLy, VatPercent = 10m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var caPhe = new Item { Code = "CAPHE", Name = "Ca phe", BaseUom = uomLy, VatPercent = 8m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var priceTable = new PriceTable { Code = "PT", Name = "Default", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var variant = new PriceVariant { PriceTable = priceTable, Code = "PV", Name = "Base", AppliesToAllAreas = true, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var pePho = new PriceEntry { PriceVariant = variant, Item = pho, Price = 50_000m, IsVatIncluded = false, CreatedAt = now, UpdatedAt = now };
        var peBia = new PriceEntry { PriceVariant = variant, Item = bia, Price = 22_000m, IsVatIncluded = false, CreatedAt = now, UpdatedAt = now };
        var peCoca = new PriceEntry { PriceVariant = variant, Item = coca, Price = 15_000m, IsVatIncluded = false, CreatedAt = now, UpdatedAt = now };
        var peTraDa = new PriceEntry { PriceVariant = variant, Item = traDa, Price = 5_000m, IsVatIncluded = true, CreatedAt = now, UpdatedAt = now };
        var peCaPhe = new PriceEntry { PriceVariant = variant, Item = caPhe, Price = 20_000m, IsVatIncluded = true, CreatedAt = now, UpdatedAt = now };

        var dp1 = new DiscountPolicy { Code = "GIAM10", Name = "Bill 200k giam 10%", DiscountType = DiscountType.TicketThreshold, IsAutoApply = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        dp1.Conditions.Add(new DiscountPolicyCondition { DiscountPolicy = dp1, ThresholdAmount = 200_000m, ApplyType = DiscountApplyType.Percent, DiscountValue = 10m, DisplayOrder = 1, CreatedAt = now, UpdatedAt = now });
        dp1.Conditions.Add(new DiscountPolicyCondition { DiscountPolicy = dp1, ThresholdAmount = 500_000m, ApplyType = DiscountApplyType.Percent, DiscountValue = 15m, DisplayOrder = 2, CreatedAt = now, UpdatedAt = now });

        var dp2 = new DiscountPolicy { Code = "GIAM100", Name = "Bill 1M giam 100k", DiscountType = DiscountType.TicketThreshold, IsAutoApply = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        dp2.Conditions.Add(new DiscountPolicyCondition { DiscountPolicy = dp2, ThresholdAmount = 1_000_000m, ApplyType = DiscountApplyType.Fixed, DiscountValue = 100_000m, DisplayOrder = 1, CreatedAt = now, UpdatedAt = now });

        var cat = new Category { Code = "HANG_BAN", Name = "Hang ban", Level = 0, Path = "1;", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var catSub = new Category { Code = "DOUONG", Name = "Do uong", Parent = cat, Level = 1, Path = "1;999;", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, mgrRole, manager, reasonActive, reasonInactive, counter, area, table, shift,
            uomPhan, uomLon, uomLy, pho, bia, coca, traDa, caPhe,
            priceTable, variant, pePho, peBia, peCoca, peTraDa, peCaPhe, dp1, dp2);
        await _ctx.SaveChangesAsync();
        cat.Path = $"1;{cat.Id};"; catSub.Path = $"1;{cat.Id};{catSub.Id};";
        await _ctx.SaveChangesAsync();

        _ctx.ItemCategories.AddRange(
            new ItemCategory { Item = pho, Category = catSub, IsMain = true, CreatedAt = now },
            new ItemCategory { Item = bia, Category = catSub, IsMain = true, CreatedAt = now },
            new ItemCategory { Item = coca, Category = catSub, IsMain = true, CreatedAt = now },
            new ItemCategory { Item = traDa, Category = catSub, IsMain = true, CreatedAt = now },
            new ItemCategory { Item = caPhe, Category = catSub, IsMain = true, CreatedAt = now }
        );
        _ctx.AreaMenuCategories.Add(new AreaMenuCategory { Area = area, Category = catSub, CreatedAt = now });

        drawer.OpenedByStaffAccountId = staff.Id; drawer.ShiftId = shift.Id;
        _ctx.AddRange(drawer);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _tableId = table.Id; _shiftId = shift.Id;
        _managerId = manager.Id; _reasonActiveId = reasonActive.Id; _reasonInactiveId = reasonInactive.Id;
        _phoId = pho.Id; _biaId = bia.Id; _cocaId = coca.Id; _traDaId = traDa.Id; _caPheId = caPhe.Id;
    }
}

internal static class CreateStaff
{
    public static ICurrentStaff Staff(int id)
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(id);
        return s;
    }
    public static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 6, 8, 10, 0, 0, DateTimeKind.Utc));
        return c;
    }
    public static IRoundingConfig RoundingConfig()
    {
        var rc = Substitute.For<IRoundingConfig>();
        rc.GetDigits(Arg.Any<string>()).Returns(2);
        return rc;
    }
}
