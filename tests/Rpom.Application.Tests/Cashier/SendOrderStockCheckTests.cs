using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Inventory;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.AcquireTableLock;
using Rpom.Application.Cashier.AddCartItem;
using Rpom.Application.Cashier.OpenTicket;
using Rpom.Application.Cashier.SendOrder;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Inventory;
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

/// <summary>SendOrder pre-send stock/ingredient feasibility gate (recipe BOM + direct stockable).</summary>
public sealed class SendOrderStockCheckTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _tableId, _dishId;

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
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    // Stock (8) alone is above threshold (5), but this batch consumes 4 (2 portions × 2/portion) →
    // available = 8 − 0 − 4 = 4 < 5 → send blocked with 409 (proves the batch demand is counted).
    [Fact]
    public async Task Send_Blocked_When_Batch_Demand_Drops_Below_Threshold()
    {
        long ticketId = await SeedAndOpenAsync(materialStock: 8m, threshold: 5m);
        var addRes = await Add().Handle(new AddCartItem.Command(ticketId, _dishId, 2m, null, []), CancellationToken.None);
        addRes.IsSuccess.Should().BeTrue();

        var send = await Send(ticketId);

        send.IsFailure.Should().BeTrue();
        send.Error.Code.Should().Be("Order.InsufficientStock");
        send.Error.Type.Should().Be(ErrorType.Conflict);
        send.Error.Description.Should().Contain("Thịt");

        // Nothing was sent: cart still holds the line, no OrderItem exists.
        (await _ctx.OrderItems.AnyAsync(oi => oi.TicketId == ticketId)).Should().BeFalse();
        (await _ctx.CartItems.CountAsync()).Should().Be(1);
    }

    // Stock (10) − batch demand (4) = 6 ≥ threshold (5) → send goes through.
    [Fact]
    public async Task Send_Succeeds_When_Stock_Stays_At_Or_Above_Threshold()
    {
        long ticketId = await SeedAndOpenAsync(materialStock: 10m, threshold: 5m);
        var addRes = await Add().Handle(new AddCartItem.Command(ticketId, _dishId, 2m, null, []), CancellationToken.None);
        addRes.IsSuccess.Should().BeTrue();

        var send = await Send(ticketId);

        send.IsSuccess.Should().BeTrue();
        (await _ctx.OrderItems.CountAsync(oi => oi.TicketId == ticketId)).Should().Be(1);
    }

    private Task<Result<SendOrder.Response>> Send(long ticketId) =>
        new SendOrder.Handler(_ctx, Staff(), Clock(), Guard(), TicketRecompute(), StockAvail(), Version(),
                Substitute.For<IPrintJobEnqueuer>())
            .Handle(new SendOrder.Command(ticketId, null), CancellationToken.None);

    private async Task<long> SeedAndOpenAsync(decimal materialStock, decimal? threshold)
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngân", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 0m, ServiceChargeVatPercent = 0m, CreatedAt = now, UpdatedAt = now };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        var drawer = new CashDrawerSession { Counter = counter, OpenedByStaffAccountId = 0, Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now };
        var station = new KitchenStation { Code = "BEP", Name = "Bếp", IsActive = true, CreatedAt = now, UpdatedAt = now };

        var uom = new Uom { Code = "phan", Name = "Phần", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dish = new Item { Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var material = new Item { Code = "MEAT", Name = "Thịt", BaseUom = uom, VatPercent = 0m, IsStockable = true, HasRecipe = false, LowStockThreshold = threshold, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var priceTable = new PriceTable { Code = "PT", Name = "Default", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var variant = new PriceVariant { PriceTable = priceTable, Code = "PV", Name = "Base", AppliesToAllAreas = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var entry = new PriceEntry { PriceVariant = variant, Item = dish, Price = 50000m, IsVatIncluded = false, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, counter, area, table, shift, station, uom, dish, material, priceTable, variant, entry);
        await _ctx.SaveChangesAsync();

        _ctx.Add(new BomLine { SellableItemId = dish.Id, MaterialItemId = material.Id, Quantity = 2m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now });
        _ctx.Add(new ItemStock { ItemId = material.Id, CurrentQty = materialStock, UpdatedAt = now });
        drawer.OpenedByStaffAccountId = staff.Id;
        drawer.ShiftId = shift.Id;
        _ctx.Add(drawer);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _tableId = table.Id; _dishId = dish.Id;

        await new AcquireTableLock.Handler(_ctx, Staff(), Clock(), Version(), Config(),
                TicketTableTestDoubles.QuickServiceMode(), Guard())
            .Handle(new AcquireTableLock.Command(_tableId), CancellationToken.None);
        var open = await new OpenTicket.Handler(_ctx, Staff(), Clock(), Guard(), Version(),
                TicketTableTestDoubles.QuickServiceMode(), TicketTableTestDoubles.RowLock(_ctx), TicketTableTestDoubles.AllowHold())
            .Handle(new OpenTicket.Command(_tableId, 2, null), CancellationToken.None);
        return open.Value.TicketId;
    }

    private AddCartItem.Handler Add() => new(
        _ctx, Staff(), Clock(), Guard(), new MenuPriceResolver(_ctx), Rc(), Cart(), Version());

    private TableOperationGuard Guard() => new(_ctx, Clock(), Config());
    private CartRecomputeService Cart() => new(_ctx, Rc(), Clock());
    private TicketRecomputeService TicketRecompute() => new(_ctx, Rc(), Clock());
    private IStockAvailabilityService StockAvail() => new StockAvailabilityService(_ctx, new UomConverter(_ctx));
    private static IVersionService Version() => Substitute.For<IVersionService>();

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

    private IRoundingConfig Rc()
    {
        var rc = Substitute.For<IRoundingConfig>();
        foreach (var kv in RoundingKeys.Defaults) rc.GetDigits(kv.Key).Returns(kv.Value);
        return rc;
    }

    private static IConfigValueService Config()
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        return c;
    }
}
