using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Cashier.GetTicketInvoiceLines;
using Rpom.Application.EInvoicing;
using Rpom.Domain.Access;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class GetTicketInvoiceLinesTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private DateTime _now;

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
        _now = DateTime.UtcNow;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Closed_ticket_with_invoice_but_no_einvoice_still_returns_lines()
    {
        // Regression: EInvoice is only created when einvoice.enabled=true, but TicketInvoice
        // (the close-time bill snapshot) is created for EVERY closed ticket. The item-lines
        // tab must not depend on an EInvoice row existing.
        long ticketId = await SeedTicketWithInvoiceAsync("T-101");

        var handler = new GetTicketInvoiceLines.Handler(_ctx);
        var result = await handler.Handle(new GetTicketInvoiceLines.Query(ticketId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().HaveCount(2);
        var line = result.Value.Lines[0];
        line.ItemName.Should().Be("Phở");
        line.AmountWithoutVat.Should().Be(100000m);
        line.VatAmount.Should().Be(8000m);

        var serviceCharge = result.Value.Lines[1];
        serviceCharge.ItemCode.Should().Be("SERVICE_CHARGE");
        serviceCharge.AmountWithoutVat.Should().Be(5000m);
        serviceCharge.VatAmount.Should().Be(400m);
        result.Value.Lines.Sum(x => x.TotalAmount).Should().Be(113400m);

        TicketInvoice snapshot = await _ctx.TicketInvoices.AsNoTracking()
            .SingleAsync(x => x.TicketId == ticketId);
        List<TicketInvoiceLine> snapshotLines = await _ctx.TicketInvoiceLines.AsNoTracking()
            .Where(x => x.TicketInvoiceId == snapshot.Id)
            .OrderBy(x => x.DisplayOrder)
            .ToListAsync();
        var payload = EInvoicePayloadBuilder.Build(
            new EInvoice { TicketId = ticketId, CustomerName = "Khách lẻ" },
            snapshot, snapshotLines, "1C25MYY", "TM/CK", new DateOnly(2026, 1, 15)).Value;

        result.Value.Lines.Select(x => new
            {
                x.ItemCode, x.ItemName, x.UomName, x.Quantity, x.UnitPrice, x.VatPercent,
                x.AmountWithoutVat, x.VatAmount, x.TotalAmount, Order = x.DisplayOrder
            })
            .Should().Equal(payload.Lines.Select(x => new
            {
                x.ItemCode, x.ItemName, UomName = x.UnitName, x.Quantity, x.UnitPrice,
                VatPercent = decimal.Parse(x.TaxRateCode),
                x.AmountWithoutVat, x.VatAmount, x.TotalAmount, Order = x.Ordinal
            }));
    }

    [Fact]
    public async Task Ticket_without_invoice_snapshot_returns_NotFound()
    {
        long ticketId = await SeedTicketWithoutInvoiceAsync("T-102");

        var handler = new GetTicketInvoiceLines.Handler(_ctx);
        var result = await handler.Handle(new GetTicketInvoiceLines.Query(ticketId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(TicketInvoiceErrors.NotFound);
    }

    // ==================== Seed helpers ====================

    private async Task<(Counter counter, Area area, Table table, Shift shift, StaffAccount staff, CashDrawerSession drawer, Ticket ticket)>
        SeedTicketBaseAsync(string ticketCode)
    {
        var counter = new Counter { Name = "Q1-" + ticketCode, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { CounterId = counter.Id, Name = "Khu A-" + ticketCode, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { AreaId = area.Id, Code = "B1", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Tables.Add(table);
        await _ctx.SaveChangesAsync();

        var shift = new Shift { Code = "S_MORNING-" + ticketCode, Name = "Morning", BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();

        var role = new Role { Code = "OWNER-" + ticketCode, Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Roles.Add(role);
        await _ctx.SaveChangesAsync();

        var staff = new StaffAccount { Username = "o_" + ticketCode, PasswordHash = "x", FullName = "Owner", RoleId = role.Id, IsActive = true, IsLocked = false, CreatedAt = _now, UpdatedAt = _now };
        _ctx.StaffAccounts.Add(staff);
        await _ctx.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id, OpenedAt = _now.AddHours(-2),
            OpeningCash = 1_000_000, Status = CashDrawerStatus.Open,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = ticketCode, CounterId = counter.Id, AreaId = area.Id, TableId = table.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Status = TicketStatus.Closed, GuestCount = 2,
            Subtotal = 100000, TotalAmount = 113400,
            OpenedAt = _now.AddHours(-1), ClosedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        return (counter, area, table, shift, staff, drawer, ticket);
    }

    private async Task<long> SeedTicketWithInvoiceAsync(
        string ticketCode,
        decimal subtotal = 100000m,
        decimal discountAmount = 0m,
        decimal serviceChargeAmount = 5000m,
        decimal vatAmount = 8400m,
        decimal totalAmount = 113400m)
    {
        var (counter, area, table, shift, staff, _, ticket) = await SeedTicketBaseAsync(ticketCode);

        var snap = new TicketInvoice
        {
            TicketId = ticket.Id, TicketCode = ticket.Code,
            CounterId = counter.Id, AreaId = area.Id, ShiftId = shift.Id,
            TableId = table.Id, TableCode = table.Code,
            GuestCount = 2, WaiterName = "Staff", ClosedByName = "Staff",
            Subtotal = subtotal, DiscountAmount = discountAmount, ServiceChargeAmount = serviceChargeAmount,
            ServiceChargeVatPercent = serviceChargeAmount > 0 ? 8m : 0m,
            VatAmount = vatAmount, TotalAmount = totalAmount,
            OpenedAt = ticket.OpenedAt, ClosedAt = _now, CreatedAt = _now,
            Lines = new List<TicketInvoiceLine>
            {
                new()
                {
                    ItemId = 1, ItemCode = "HH001", ItemName = "Phở", UomCode = "PHAN", UomName = "Phần",
                    Quantity = 1, UnitPrice = subtotal, LineSubtotal = subtotal, TotalDiscount = discountAmount,
                    ServiceChargeAmount = serviceChargeAmount, VatPercent = 8,
                    VatItemAmount = serviceChargeAmount > 0 ? 8000m : vatAmount,
                    ServiceChargeVatPercent = serviceChargeAmount > 0 ? 8m : 0m,
                    VatScAmount = serviceChargeAmount > 0 ? 400m : 0m,
                    VatAmount = vatAmount, TotalAmount = totalAmount,
                    DisplayOrder = 1, CreatedAt = _now
                }
            }
        };
        _ctx.TicketInvoices.Add(snap);
        await _ctx.SaveChangesAsync();

        // Deliberately NO EInvoice row — deployments with einvoice.enabled=false never create one.
        return ticket.Id;
    }

    private async Task<long> SeedTicketWithoutInvoiceAsync(string ticketCode)
    {
        var (_, _, _, _, _, _, ticket) = await SeedTicketBaseAsync(ticketCode);
        return ticket.Id;
    }
}
