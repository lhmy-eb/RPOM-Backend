using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Pricing;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Pricing;

/// <summary>
/// End-to-end smoke for <see cref="TicketRecomputeService"/> against a real Postgres
/// container: seed a minimal valid Ticket graph → recompute → assert header rollup
/// + TicketItemSum buckets. The pure pricing math is covered by PricingCalculatorTests;
/// this verifies service wiring (load → recompute lines → rebuild buckets → roll up header).
/// </summary>
public sealed class TicketRecomputeIntegrationTests : IAsyncLifetime
{
    // pgvector image — the schema declares a vector(1536) column (RagDocumentChunk.Embedding),
    // so the migration runs CREATE EXTENSION vector, unavailable in the base postgres image.
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _db.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IRoundingConfig DefaultRc()
    {
        var rc = Substitute.For<IRoundingConfig>();
        foreach (var kv in RoundingKeys.Defaults)
        {
            rc.GetDigits(kv.Key).Returns(kv.Value);
        }

        return rc;
    }

    private TicketRecomputeService BuildService(IDateTimeProvider clock) =>
        new(_ctx, DefaultRc(), clock);

    [Fact]
    public async Task Recompute_RollsUpTicketHeader_FromOrderItems()
    {
        // Arrange
        var ticketId = await SeedTicketWithTwoLinesAsync();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(new DateTime(2026, 6, 6, 8, 0, 0, DateTimeKind.Utc));

        var svc = BuildService(clock);

        // Act
        await svc.RecomputeAsync(ticketId, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        // Assert — header rollup (pricing spec §6: 2 Bia @50000 VAT10 + 1 Phở @80000 VAT8, SC 10% scVat 10%)
        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.Subtotal.Should().Be(180000m);
        ticket.ServiceChargeAmount.Should().Be(18000m);
        ticket.VatAmount.Should().Be(18200m);
        ticket.TotalAmount.Should().Be(216200m);

        var buckets = await _ctx.TicketItemSums.AsNoTracking()
            .Where(s => s.TicketId == ticketId).ToListAsync();
        buckets.Should().HaveCount(2);
        buckets.Sum(x => x.TotalVatItem).Should().Be(16400m);
        buckets.Sum(x => x.TotalVatSc).Should().Be(1800m);
        buckets.Should().OnlyContain(x => x.TotalVat == x.TotalVatItem + x.TotalVatSc);
    }

    [Fact]
    public async Task Recompute_UsesVatOfAggregateServiceChargeAndRemainsDeterministic()
    {
        long ticketId = await SeedTicketWithTwoLinesAsync();
        Ticket ticketToAdjust = await _ctx.Tickets.FirstAsync(x => x.Id == ticketId);
        ticketToAdjust.ServiceChargePercent = 5m;
        ticketToAdjust.ServiceChargeVatPercent = 8m;

        List<OrderItem> linesToAdjust = await _ctx.OrderItems
            .Where(x => x.TicketId == ticketId)
            .OrderBy(x => x.Id)
            .ToListAsync();
        foreach (OrderItem line in linesToAdjust)
        {
            line.Quantity = 1m;
            line.UnitPrice = 80_100m;
        }

        await _ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(new DateTime(2026, 6, 6, 8, 0, 0, DateTimeKind.Utc));
        TicketRecomputeService service = BuildService(clock);

        await service.RecomputeAsync(ticketId, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        Ticket ticket = await _ctx.Tickets.AsNoTracking().SingleAsync(x => x.Id == ticketId);
        List<TicketItemSum> sums = await _ctx.TicketItemSums.AsNoTracking()
            .Where(x => x.TicketId == ticketId)
            .ToListAsync();
        List<OrderItem> firstPass = await _ctx.OrderItems.AsNoTracking()
            .Where(x => x.TicketId == ticketId)
            .OrderBy(x => x.Id)
            .ToListAsync();

        ticket.ServiceChargeAmount.Should().Be(8_010m);
        sums.Sum(x => x.TotalVatSc).Should().Be(641m);
        ticket.VatAmount.Should().Be(sums.Sum(x => x.TotalVat));
        ticket.TotalAmount.Should().Be(sums.Sum(x => x.TotalAmount));
        firstPass.Select(x => x.VatScAmount).Should().Equal(321m, 320m);

        await service.RecomputeAsync(ticketId, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        List<OrderItem> secondPass = await _ctx.OrderItems.AsNoTracking()
            .Where(x => x.TicketId == ticketId)
            .OrderBy(x => x.Id)
            .ToListAsync();
        secondPass.Select(x => new { x.VatScAmount, x.VatAmount, x.LineTotal })
            .Should().BeEquivalentTo(
                firstPass.Select(x => new { x.VatScAmount, x.VatAmount, x.LineTotal }),
                options => options.WithStrictOrdering());
    }

    [Fact]
    public async Task CartRecompute_UsesVatOfAggregateDraftServiceCharge()
    {
        long ticketId = await SeedTicketWithTwoLinesAsync();
        Ticket ticket = await _ctx.Tickets.FirstAsync(x => x.Id == ticketId);
        ticket.ServiceChargePercent = 5m;
        ticket.ServiceChargeVatPercent = 8m;

        Item[] items = await _ctx.Items.OrderBy(x => x.Id).Take(2).ToArrayAsync();
        Uom uom = await _ctx.Uoms.FirstAsync();
        var now = new DateTime(2026, 6, 6, 8, 0, 0, DateTimeKind.Utc);
        var order = new Order
        {
            TicketId = ticketId,
            OrderNumber = 2,
            Status = OrderStatus.Draft,
            CreatedAt = now,
            UpdatedAt = now
        };
        var first = new CartItem
        {
            Order = order,
            Item = items[0],
            ItemCode = items[0].Code,
            ItemName = items[0].Name,
            Uom = uom,
            UomCode = uom.Code,
            UomName = uom.Name,
            Quantity = 1m,
            UnitPrice = 100m,
            VatPercent = 0m,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 8m,
            CreatedAt = now,
            UpdatedAt = now
        };
        var second = new CartItem
        {
            Order = order,
            Item = items[1],
            ItemCode = items[1].Code,
            ItemName = items[1].Name,
            Uom = uom,
            UomCode = uom.Code,
            UomName = uom.Name,
            Quantity = 1m,
            UnitPrice = 100m,
            VatPercent = 0m,
            ServiceChargePercent = 5m,
            ServiceChargeVatPercent = 8m,
            CreatedAt = now,
            UpdatedAt = now
        };
        _ctx.AddRange(order, first, second);
        await _ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(now);
        var service = new CartRecomputeService(_ctx, DefaultRc(), clock);

        await service.RecomputeAsync(order.Id, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        List<CartItem> cartItems = await _ctx.CartItems.AsNoTracking()
            .Where(x => x.OrderId == order.Id)
            .OrderBy(x => x.Id)
            .ToListAsync();
        cartItems.Sum(x => x.VatScAmount).Should().Be(1m);
        cartItems.Sum(x => x.VatAmount).Should().Be(
            cartItems.Sum(x => x.VatItemAmount) + 1m);
        cartItems.Select(x => x.VatScAmount).Should().Equal(1m, 0m);
        cartItems.Select(x => x.LineTotal).Should().Equal(106m, 105m);
    }

    [Fact]
    public async Task CartRecompute_MixedDraftWithoutEnoughPositiveVatKeepsProvisionalValues()
    {
        long ticketId = await SeedTicketWithTwoLinesAsync();
        Ticket ticket = await _ctx.Tickets.FirstAsync(x => x.Id == ticketId);
        ticket.ServiceChargeVatPercent = 8m;

        Item item = await _ctx.Items.FirstAsync();
        Uom uom = await _ctx.Uoms.FirstAsync();
        var now = new DateTime(2026, 6, 6, 8, 0, 0, DateTimeKind.Utc);
        var order = new Order
        {
            TicketId = ticketId,
            OrderNumber = 2,
            Status = OrderStatus.Draft,
            CreatedAt = now,
            UpdatedAt = now
        };
        decimal[] quantities = [1m, -1m, -1m, -1m];
        foreach (decimal quantity in quantities)
        {
            _ctx.CartItems.Add(new CartItem
            {
                Order = order,
                Item = item,
                ItemCode = item.Code,
                ItemName = item.Name,
                Uom = uom,
                UomCode = uom.Code,
                UomName = uom.Name,
                Quantity = quantity,
                UnitPrice = 100m,
                VatPercent = 0m,
                ServiceChargePercent = 5m,
                ServiceChargeVatPercent = 8m,
                CreatedAt = now,
                UpdatedAt = now
            });
        }

        await _ctx.SaveChangesAsync();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(now);
        var service = new CartRecomputeService(_ctx, DefaultRc(), clock);

        await service.RecomputeAsync(order.Id, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        List<CartItem> cartItems = await _ctx.CartItems.AsNoTracking()
            .Where(x => x.OrderId == order.Id)
            .ToListAsync();
        cartItems.Sum(x => x.ServiceChargeAmount).Should().Be(-10m);
        cartItems.Sum(x => x.VatScAmount).Should().Be(0m);
        cartItems.Should().OnlyContain(x => x.VatScAmount == 0m);
    }

    [Fact] // a discount applied after the customer already paid must surface the overpayment
    public async Task Recompute_WhenPaidExceedsTotal_SetsRefundAmountToTheOverpayment()
    {
        long ticketId = await SeedTicketWithTwoLinesAsync();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(new DateTime(2026, 6, 6, 8, 0, 0, DateTimeKind.Utc));

        // Customer settles 300000 against a ticket that rolls up to 216200.
        await SeedSuccessfulPaymentAsync(ticketId, 300000m);

        await BuildService(clock).RecomputeAsync(ticketId, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.TotalAmount.Should().Be(216200m);
        ticket.PaidAmount.Should().Be(300000m);
        ticket.RefundAmount.Should().Be(83800m);
    }

    [Fact] // the common case must stay untouched — no phantom refund on an exactly-settled ticket
    public async Task Recompute_WhenPaidMatchesTotal_LeavesRefundAmountAtZero()
    {
        long ticketId = await SeedTicketWithTwoLinesAsync();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(new DateTime(2026, 6, 6, 8, 0, 0, DateTimeKind.Utc));

        await SeedSuccessfulPaymentAsync(ticketId, 216200m);

        await BuildService(clock).RecomputeAsync(ticketId, CancellationToken.None);
        await _ctx.SaveChangesAsync();

        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.PaidAmount.Should().Be(216200m);
        ticket.RefundAmount.Should().Be(0m);
    }

    private async Task SeedSuccessfulPaymentAsync(long ticketId, decimal amount)
    {
        var now = new DateTime(2026, 6, 6, 7, 30, 0, DateTimeKind.Utc);
        int staffId = await _ctx.StaffAccounts.Select(s => s.Id).FirstAsync();

        var method = new PaymentMethod
        {
            Code = PaymentMethodCodes.Cash, Name = "Tiền mặt", IsActive = true,
            CreatedAt = now, UpdatedAt = now,
        };
        _ctx.PaymentMethods.Add(method);
        await _ctx.SaveChangesAsync();

        _ctx.TicketPaymentDetails.Add(new TicketPaymentDetail
        {
            TicketId = ticketId,
            PaymentMethodId = method.Id,
            Amount = amount,
            Status = TicketPaymentStatus.Success,
            ProcessedAt = now,
            ProcessedByStaffId = staffId,
            CreatedAt = now,
            UpdatedAt = now,
        });

        // The payment handlers always write the row AND roll PaidAmount forward
        // (RefreshPaymentTotalsService / the webhook's PaidAmount +=). Mirror both here, or the
        // ticket would claim nothing was ever paid.
        Ticket ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        ticket.PaidAmount = amount;
        await _ctx.SaveChangesAsync();
    }

    /// <summary>
    /// Seeds the minimal NOT NULL graph via EF entity objects (EF assigns FKs and
    /// identity PKs, orders inserts). Counter→Area→Table, Shift, Role→StaffAccount→
    /// CashDrawerSession, Uom→Item, then Ticket (SC 10%, scVat 10%, OPEN) with an
    /// Order holding 2 PENDING OrderItems. Returns the ticket id.
    /// </summary>
    private async Task<long> SeedTicketWithTwoLinesAsync()
    {
        var now = new DateTime(2026, 6, 6, 7, 0, 0, DateTimeKind.Utc);

        var counter = new Counter { Name = "Counter 1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area
        {
            Counter = counter,
            Name = "Area A",
            DisplayOrder = 1,
            IsActive = true,
            ServiceChargePercent = 10m,
            ServiceChargeVatPercent = 10m,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var shift = new Shift
        {
            Code = "S_MORNING",
            Name = "Morning",
            BeginTime = new TimeOnly(6, 0),
            EndTime = new TimeOnly(14, 0),
            IsNextDay = false,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount
        {
            Username = "cashier1",
            PasswordHash = "x",
            FullName = "Cashier One",
            Role = role,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var drawer = new CashDrawerSession
        {
            Counter = counter,
            Shift = shift,
            OpenedByStaff = staff,
            OpenedAt = now,
            OpeningCash = 0m,
            Status = CashDrawerStatus.Open,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var uom = new Uom { Code = "lon", Name = "Lon", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var bia = new Item { Code = "BIA01", Name = "Bia", BaseUom = uom, VatPercent = 10m, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var pho = new Item { Code = "PHO01", Name = "Pho", BaseUom = uom, VatPercent = 8m, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var ticket = new Ticket
        {
            Code = "T-2026-0001",
            Table = table,
            Area = area,
            Counter = counter,
            CashDrawerSession = drawer,
            Shift = shift,
            GuestCount = 1,
            Status = TicketStatus.Open,
            OpenedAt = now,
            ServiceChargePercent = 10m,
            ServiceChargeVatPercent = 10m,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var order = new Order
        {
            Ticket = ticket,
            OrderNumber = 1,
            Status = OrderStatus.Sent,
            SentAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var biaLine = new OrderItem
        {
            Order = order,
            Ticket = ticket,
            Item = bia,
            ItemCode = "BIA01",
            ItemName = "Bia",
            Uom = uom,
            UomCode = "lon",
            UomName = "Lon",
            Quantity = 2m,
            UnitPrice = 50000m,
            VatPercent = 10m,
            Status = OrderItemStatus.Pending,
            SentAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var phoLine = new OrderItem
        {
            Order = order,
            Ticket = ticket,
            Item = pho,
            ItemCode = "PHO01",
            ItemName = "Pho",
            Uom = uom,
            UomCode = "to",
            UomName = "To",
            Quantity = 1m,
            UnitPrice = 80000m,
            VatPercent = 8m,
            Status = OrderItemStatus.Pending,
            SentAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };

        _ctx.AddRange(counter, area, table, shift, role, staff, drawer, uom, bia, pho, ticket, order, biaLine, phoLine);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }
}
