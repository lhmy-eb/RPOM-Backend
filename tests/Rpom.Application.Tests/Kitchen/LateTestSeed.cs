using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     Postgres-backed fixture seeding the minimal graph (Uom → Item → KitchenStation →
///     Area → Table → Ticket → Order) shared by kitchen late-detection tests. Each test
///     only needs to add its own OrderItem rows via <see cref="AddPendingLineAsync" />.
/// </summary>
public sealed class LateTestSeed : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    public ApplicationDbContext Ctx { get; private set; } = null!;
    public int StationId { get; private set; }
    public int ItemFastId { get; private set; } // PrepMinutes = 5
    public int ItemSlowId { get; private set; } // PrepMinutes = null -> global fallback
    public long TicketId { get; private set; }
    public long OrderId { get; private set; }
    public int TableId { get; private set; }

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        Ctx = new ApplicationDbContext(options);
        await Ctx.Database.MigrateAsync();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await Ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    /// <summary>Add a PENDING kitchen line sent minutesAgo before now.</summary>
    public async Task<long> AddPendingLineAsync(int itemId, DateTime now, int minutesAgo, int? stationOverride = null)
    {
        var item = await Ctx.Items.FindAsync(itemId);
        var sentAt = now.AddMinutes(-minutesAgo);
        var oi = new OrderItem
        {
            OrderId = OrderId,
            TicketId = TicketId,
            ItemId = itemId,
            ItemCode = item!.Code,
            ItemName = item.Name,
            UomId = item.BaseUomId,
            UomCode = "PLATE",
            UomName = "Đĩa",
            Quantity = 1,
            KitchenStationId = stationOverride ?? item.KitchenStationId,
            Status = OrderItemStatus.Pending,
            SentAt = sentAt,
            CreatedAt = sentAt,
            UpdatedAt = sentAt
        };
        Ctx.OrderItems.Add(oi);
        await Ctx.SaveChangesAsync();
        return oi.Id;
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;

        var role = new Role
        {
            Code = "KITCHEN", Name = "Kitchen", IsSystemRole = true, IsActive = true,
            CreatedAt = now, UpdatedAt = now
        };
        var staff = new StaffAccount
        {
            Username = "k", PasswordHash = "x", FullName = "Bếp", Role = role,
            IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now
        };
        var counter = new Counter { Name = "C1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift
        {
            Code = "S1", Name = "Ca sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = now, UpdatedAt = now
        };
        var station = new KitchenStation
        {
            Code = "BN", Name = "Bếp Nóng", IsActive = true, CreatedAt = now, UpdatedAt = now
        };
        var uom = new Uom { Code = "PLATE", Name = "Đĩa", IsActive = true, CreatedAt = now, UpdatedAt = now };

        Ctx.AddRange(role, staff, counter, shift, station, uom);
        await Ctx.SaveChangesAsync();
        StationId = station.Id;

        var area = new Area
        {
            Counter = counter, Name = "Tầng 1", DisplayOrder = 1, IsActive = true,
            ServiceChargePercent = 0m, ServiceChargeVatPercent = 0m, CreatedAt = now, UpdatedAt = now
        };
        Ctx.Areas.Add(area);
        await Ctx.SaveChangesAsync();

        var table = new Table
        {
            Area = area, Code = "B01", SeatCount = 4, Status = TableStatus.Available,
            IsActive = true, CreatedAt = now, UpdatedAt = now
        };
        Ctx.Tables.Add(table);
        await Ctx.SaveChangesAsync();
        TableId = table.Id;

        var fast = new Item
        {
            Code = "FAST", Name = "Món nhanh", BaseUomId = uom.Id, VatPercent = 0,
            KitchenStationId = station.Id, PrepMinutes = 5, IsActive = true, CreatedAt = now, UpdatedAt = now
        };
        var slow = new Item
        {
            Code = "SLOW", Name = "Món chậm", BaseUomId = uom.Id, VatPercent = 0,
            KitchenStationId = station.Id, PrepMinutes = null, IsActive = true, CreatedAt = now, UpdatedAt = now
        };
        Ctx.Items.AddRange(fast, slow);
        await Ctx.SaveChangesAsync();
        ItemFastId = fast.Id;
        ItemSlowId = slow.Id;

        var drawer = new CashDrawerSession
        {
            Counter = counter, Shift = shift, OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now
        };
        Ctx.CashDrawerSessions.Add(drawer);
        await Ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = "T001", TableId = table.Id, AreaId = area.Id, CounterId = counter.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Status = TicketStatus.Open, OpenedAt = now, CreatedAt = now, UpdatedAt = now
        };
        Ctx.Tickets.Add(ticket);
        await Ctx.SaveChangesAsync();
        TicketId = ticket.Id;

        var order = new Order
        {
            TicketId = ticket.Id, OrderNumber = 1, Status = OrderStatus.Sent, SentAt = now,
            CreatedByStaffId = staff.Id, CreatedAt = now, UpdatedAt = now
        };
        Ctx.Orders.Add(order);
        await Ctx.SaveChangesAsync();
        OrderId = order.Id;
    }
}
