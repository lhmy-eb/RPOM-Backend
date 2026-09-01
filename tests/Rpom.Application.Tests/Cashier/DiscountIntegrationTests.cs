using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.AcquireTableLock;
using Rpom.Application.Cashier.AddCartItem;
using Rpom.Application.Cashier.ApplyDiscountPolicy;
using Rpom.Application.Cashier.OpenTicket;
using Rpom.Application.Cashier.RemoveDiscount;
using Rpom.Application.Cashier.SendOrder;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Inventory;
using Rpom.Infrastructure.Pricing;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class DiscountIntegrationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _tableId, _shiftId, _item1Id, _item2Id, _policyId, _fixedPolicyId;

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
    public async Task Apply_TicketThreshold_Percent_SetsDiscount()
    {
        var ticketId = await OpenAndSendAsync();

        var apply = await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);
        apply.IsSuccess.Should().BeTrue();
        apply.Value.DiscountAmount.Should().BeGreaterThan(0);

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().Be(_policyId);
        ticket.DiscountPercent.Should().Be(10m);
    }

    [Fact] // repro of LIVE-006: settled in full, then a discount drops the total below PaidAmount
    public async Task Apply_AfterTicketWasPaidInFull_SetsRefundAmount()
    {
        var ticketId = await OpenAndSendAsync();

        var paid = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        decimal settled = paid.TotalAmount;
        paid.PaidAmount = settled;
        await _ctx.SaveChangesAsync();

        var apply = await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);
        apply.IsSuccess.Should().BeTrue();

        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.TotalAmount.Should().BeLessThan(settled);
        ticket.PaidAmount.Should().Be(settled);
        ticket.RefundAmount.Should().Be(settled - ticket.TotalAmount);
    }

    [Fact]
    public async Task Apply_PolicyNotActive_NotFound()
    {
        var ticketId = await OpenAndSendAsync();

        // Create a policy then deactivate it.
        var now = DateTime.UtcNow;
        var policy = new DiscountPolicy
        {
            Code = "INACTIVE",
            Name = "Inactive",
            DiscountType = DiscountType.TicketThreshold,
            IsAutoApply = false,
            IsActive = false,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _ctx.DiscountPolicies.Add(policy);
        await _ctx.SaveChangesAsync();

        var apply = await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, policy.Id), CancellationToken.None);
        apply.IsFailure.Should().BeTrue();
        apply.Error.Code.Should().Be("Discount.PolicyNotFound");
    }

    [Fact]
    public async Task Apply_AlreadyApplied_Conflict()
    {
        var ticketId = await OpenAndSendAsync();

        await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);

        var apply2 = await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);
        apply2.IsFailure.Should().BeTrue();
        apply2.Error.Code.Should().Be("Discount.AlreadyApplied");
    }

    [Fact]
    public async Task Apply_ThenRemove_ClearsDiscount()
    {
        var ticketId = await OpenAndSendAsync();

        await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);

        var rem = await new RemoveDiscount.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new RemoveDiscount.Command(ticketId), CancellationToken.None);
        rem.IsSuccess.Should().BeTrue();

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().BeNull();
        ticket.DiscountPercent.Should().Be(0m);
        ticket.DiscountAmount.Should().Be(0m);
    }

    [Fact]
    public async Task Remove_NoDiscount_Idempotent()
    {
        var ticketId = await OpenAndSendAsync();

        var rem = await new RemoveDiscount.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new RemoveDiscount.Command(ticketId), CancellationToken.None);
        rem.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Apply_FixedAmount_DistributesExactly()
    {
        var ticketId = await OpenAndSendAsync(quantity1: 2m, quantity2: 1m); // 2 Phở + 1 Bún

        var apply = await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _fixedPolicyId), CancellationToken.None);
        apply.IsSuccess.Should().BeTrue();
        apply.Value.DiscountAmount.Should().Be(5_000m);

        // Sum of TicketDiscountAmount across all items must equal 5,000 exactly.
        var items = await _ctx.OrderItems.Where(o => o.TicketId == ticketId).ToListAsync();
        items.Sum(o => o.TicketDiscountAmount).Should().Be(5_000m);
        items.Sum(o => o.LineSubtotal).Should().BeGreaterThan(0);
    }

    // ---- helpers ----

    /// <summary>Open a ticket, add item(s), send order → returns ticketId with an applied discount-ready state.</summary>
    private async Task<long> OpenAndSendAsync(decimal quantity1 = 1m, decimal quantity2 = 0m)
    {
        await AcquireLock();
        var ticketId = (await new OpenTicket.Handler(_ctx, Staff(), Clock(), Guard(), Version(),
                TicketTableTestDoubles.QuickServiceMode(), TicketTableTestDoubles.RowLock(_ctx), TicketTableTestDoubles.AllowHold())
            .Handle(new OpenTicket.Command(_tableId, 2, null), CancellationToken.None)).Value.TicketId;

        await new AddCartItem.Handler(_ctx, Staff(), Clock(), Guard(), new MenuPriceResolver(_ctx), Rc(), Cart(), Version())
            .Handle(new AddCartItem.Command(ticketId, _item1Id, quantity1, null, []), CancellationToken.None);

        if (quantity2 > 0)
        {
            await new AddCartItem.Handler(_ctx, Staff(), Clock(), Guard(), new MenuPriceResolver(_ctx), Rc(), Cart(), Version())
                .Handle(new AddCartItem.Command(ticketId, _item2Id, quantity2, null, []), CancellationToken.None);
        }

        await new SendOrder.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), StockGate(), Version(), Substitute.For<IPrintJobEnqueuer>())
            .Handle(new SendOrder.Command(ticketId, null), CancellationToken.None);

        return ticketId;
    }

    private async Task AcquireLock()
    {
        await new AcquireTableLock.Handler(_ctx, Staff(), Clock(), Version(), Config(),
                TicketTableTestDoubles.QuickServiceMode(), Guard())
            .Handle(new AcquireTableLock.Command(_tableId), CancellationToken.None);
    }

    private TableOperationGuard Guard() => new(_ctx, Clock(), Config());
    private CartRecomputeService Cart() => new(_ctx, Rc(), Clock());
    private TicketRecomputeService TicketRecompute() => new(_ctx, Rc(), Clock());
    private IStockAvailabilityService StockAvail() =>
        new StockAvailabilityService(
            _ctx, new UomConverter(_ctx));
    private static IVersionService Version() => Substitute.For<IVersionService>();

    // Null config → typed accessors fall back to defaults (TTL = 60s).
    private static Rpom.Application.Abstraction.Configuration.IConfigValueService Config()
    {
        var c = Substitute.For<Rpom.Application.Abstraction.Configuration.IConfigValueService>();
        c.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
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
        c.UtcNow.Returns(DateTime.UtcNow);
        return c;
    }

    private IRoundingConfig Rc()
    {
        var rc = Substitute.For<IRoundingConfig>();
        foreach (var kv in RoundingKeys.Defaults)
        {
            rc.GetDigits(kv.Key).Returns(kv.Value);
        }

        return rc;
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngân", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        var drawer = new CashDrawerSession { Counter = counter, OpenedByStaffAccountId = 0, Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now };
        var uom = new Uom { Code = "phan", Name = "Phần", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var item1 = new Item { Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 8m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var item2 = new Item { Code = "BUN", Name = "Bún", BaseUom = uom, VatPercent = 8m, IsStockable = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var priceTable = new PriceTable { Code = "PT", Name = "Default", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var variant = new PriceVariant { PriceTable = priceTable, Code = "PV", Name = "Base", AppliesToAllAreas = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var entry1 = new PriceEntry { PriceVariant = variant, Item = item1, Price = 50_000m, IsVatIncluded = false, CreatedAt = now, UpdatedAt = now };
        var entry2 = new PriceEntry { PriceVariant = variant, Item = item2, Price = 40_000m, IsVatIncluded = false, CreatedAt = now, UpdatedAt = now };

        // TICKET_THRESHOLD PERCENT policy: subtotal ≥ 10k → 10%
        var policy = new DiscountPolicy
        {
            Code = "TICKET10",
            Name = "Bill trên 10k giảm 10%",
            DiscountType = DiscountType.TicketThreshold,
            IsAutoApply = false,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var condition = new DiscountPolicyCondition
        {
            DiscountPolicy = policy,
            ThresholdAmount = 10_000m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 10m,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        // TICKET_THRESHOLD FIXED policy: subtotal ≥ 10k → 5,000đ
        var fixedPolicy = new DiscountPolicy
        {
            Code = "FIXED5K",
            Name = "Giảm thẳng 5k",
            DiscountType = DiscountType.TicketThreshold,
            IsAutoApply = false,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var fixedCondition = new DiscountPolicyCondition
        {
            DiscountPolicy = fixedPolicy,
            ThresholdAmount = 10_000m,
            ApplyType = DiscountApplyType.Fixed,
            DiscountValue = 5_000m,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        };

        _ctx.AddRange(role, staff, counter, area, table, shift, uom, item1, item2,
            priceTable, variant, entry1, entry2, policy, condition, fixedPolicy, fixedCondition);
        await _ctx.SaveChangesAsync();

        drawer.OpenedByStaffAccountId = staff.Id;
        drawer.ShiftId = shift.Id;
        _ctx.Add(drawer);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _tableId = table.Id; _shiftId = shift.Id;
        _item1Id = item1.Id; _item2Id = item2.Id;
        _policyId = policy.Id; _fixedPolicyId = fixedPolicy.Id;
    }

    /// <summary>Seed an auto-apply TICKET_THRESHOLD policy (≥10k → percent). Returns its id.</summary>
    private async Task<int> SeedAutoPolicyAsync(decimal percent = 15m)
    {
        var now = DateTime.UtcNow;
        var autoPolicy = new DiscountPolicy
        {
            Code = "AUTO15",
            Name = "Tự động giảm 15%",
            DiscountType = DiscountType.TicketThreshold,
            IsAutoApply = true,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        autoPolicy.Conditions.Add(new DiscountPolicyCondition
        {
            ThresholdAmount = 10_000m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = percent,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        });
        _ctx.DiscountPolicies.Add(autoPolicy);
        await _ctx.SaveChangesAsync();
        return autoPolicy.Id;
    }

    [Fact]
    public async Task Apply_SetsIsDiscountManual()
    {
        var ticketId = await OpenAndSendAsync();

        await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.IsDiscountManual.Should().BeTrue();
    }

    [Fact]
    public async Task SendOrder_AutoApplies_WhenNoManualIntervention()
    {
        var autoId = await SeedAutoPolicyAsync();
        var ticketId = await OpenAndSendAsync(); // 1 Phở = 50k ≥ 10k threshold

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().Be(autoId);
        ticket.IsDiscountManual.Should().BeFalse();
    }

    [Fact]
    public async Task Remove_UnlocksTicket_SoAutoReappliesOnNextSend()
    {
        var autoId = await SeedAutoPolicyAsync();

        // Send once → auto-apply attaches AUTO15.
        var ticketId = await OpenAndSendAsync();
        (await _ctx.Tickets.FirstAsync(t => t.Id == ticketId)).DiscountPolicyId.Should().Be(autoId);

        // Cashier removes the auto discount → this UNLOCKS the ticket (flag back to false).
        await new RemoveDiscount.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new RemoveDiscount.Command(ticketId), CancellationToken.None);
        var afterRemove = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        afterRemove.DiscountPolicyId.Should().BeNull();
        afterRemove.IsDiscountManual.Should().BeFalse();

        // Cashier orders more and sends again → auto-apply is free to re-attach the qualifying policy.
        await new AddCartItem.Handler(_ctx, Staff(), Clock(), Guard(), new MenuPriceResolver(_ctx), Rc(), Cart(), Version())
            .Handle(new AddCartItem.Command(ticketId, _item2Id, 1m, null, []), CancellationToken.None);
        await new SendOrder.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), StockGate(), Version(), Substitute.For<IPrintJobEnqueuer>())
            .Handle(new SendOrder.Command(ticketId, null), CancellationToken.None);

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().Be(autoId);
        ticket.IsDiscountManual.Should().BeFalse();
    }

    [Fact]
    public async Task SendOrder_AfterManualApply_DoesNotOverrideWithAuto()
    {
        await SeedAutoPolicyAsync();

        // Send once → auto-apply attaches AUTO15 (15%).
        var ticketId = await OpenAndSendAsync();

        // Cashier removes it, then manually applies TICKET10 (10%).
        await new RemoveDiscount.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new RemoveDiscount.Command(ticketId), CancellationToken.None);
        await new ApplyDiscountPolicy.Handler(
            _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, _policyId), CancellationToken.None);

        // Order more + send again → the manual TICKET10 choice must survive (not swapped for AUTO15).
        await new AddCartItem.Handler(_ctx, Staff(), Clock(), Guard(), new MenuPriceResolver(_ctx), Rc(), Cart(), Version())
            .Handle(new AddCartItem.Command(ticketId, _item2Id, 1m, null, []), CancellationToken.None);
        await new SendOrder.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), StockGate(), Version(), Substitute.For<IPrintJobEnqueuer>())
            .Handle(new SendOrder.Command(ticketId, null), CancellationToken.None);

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().Be(_policyId);
        ticket.DiscountPercent.Should().Be(10m);
    }
    private static IStockAvailabilityService StockGate()
    {
        // These tests predate the low-stock gate and do not exercise it — report no shortages.
        var stock = Substitute.For<IStockAvailabilityService>();
        stock.CheckCartAsync(Arg.Any<IReadOnlyList<long>>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<CartShortage>());
        return stock;
    }


    [Fact]
    public async Task Apply_QuantityItem_TwoMatchingItems_DiscountsBoth()
    {
        // Phở 3 × 50.000 = 150.000 → condition qty>=3 → 10% → 15.000
        // Bún 2 × 40.000 =  80.000 → condition qty>=2 → 20% → 16.000
        // Both conditions live on ONE policy. Before this change only Bún was discounted,
        // because its 16.000 beat Phở's 15.000 and the evaluator kept only the winner.
        var comboId = await SeedTwoItemQuantityPolicyAsync();
        var ticketId = await OpenAndSendAsync(quantity1: 3m, quantity2: 2m);

        var apply = await new ApplyDiscountPolicy.Handler(
                _ctx, Staff(), Clock(), Guard(), TicketRecompute(), Version())
            .Handle(new ApplyDiscountPolicy.Command(ticketId, comboId), CancellationToken.None);
        apply.IsSuccess.Should().BeTrue();

        _ctx.ChangeTracker.Clear();
        var lines = await _ctx.OrderItems.Where(o => o.TicketId == ticketId).ToListAsync();

        lines.Where(l => l.ItemId == _item1Id)
            .Should().OnlyContain(l => l.LineDiscountPercent == 10m);
        lines.Where(l => l.ItemId == _item2Id)
            .Should().OnlyContain(l => l.LineDiscountPercent == 20m);

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountAmount.Should().Be(31_000m);   // 15.000 + 16.000
    }

    [Fact]
    public async Task SendOrder_PrefersMultiItemPolicy_WhenItsTotalIsLarger()
    {
        // Two auto policies compete on the same ticket (subtotal 230.000):
        //   COMBO2 (QUANTITY_ITEM): Phở 15.000 + Bún 16.000 = 31.000
        //   AUTO15 at 10%          : 10% of 230.000          = 23.000
        // Ranking on the single best condition scored COMBO2 at 16.000 and picked the bill policy,
        // handing the customer less than the system could give.
        var comboId = await SeedTwoItemQuantityPolicyAsync(isAutoApply: true);
        await SeedAutoPolicyAsync(percent: 10m);

        var ticketId = await OpenAndSendAsync(quantity1: 3m, quantity2: 2m);

        _ctx.ChangeTracker.Clear();
        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.DiscountPolicyId.Should().Be(comboId);
        ticket.DiscountAmount.Should().Be(31_000m);
    }

    /// <summary>QUANTITY_ITEM policy naming BOTH seeded items — Phở at 10%, Bún at 20%.</summary>
    private async Task<int> SeedTwoItemQuantityPolicyAsync(bool isAutoApply = false)
    {
        var now = DateTime.UtcNow;
        var policy = new DiscountPolicy
        {
            Code = "COMBO2",
            Name = "Giảm theo món",
            DiscountType = DiscountType.QuantityItem,
            IsAutoApply = isAutoApply,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        policy.Conditions.Add(new DiscountPolicyCondition
        {
            ItemId = _item1Id,
            QuantityThreshold = 3m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 10m,
            DisplayOrder = 1,
            CreatedAt = now,
            UpdatedAt = now,
        });
        policy.Conditions.Add(new DiscountPolicyCondition
        {
            ItemId = _item2Id,
            QuantityThreshold = 2m,
            ApplyType = DiscountApplyType.Percent,
            DiscountValue = 20m,
            DisplayOrder = 2,
            CreatedAt = now,
            UpdatedAt = now,
        });
        _ctx.DiscountPolicies.Add(policy);
        await _ctx.SaveChangesAsync();
        return policy.Id;
    }
}
