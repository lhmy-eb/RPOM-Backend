using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Tickets.ListTickets;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Tickets;

public sealed class ListTicketsEInvoiceTests : IAsyncLifetime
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
    public async Task Ticket_with_einvoice_exposes_invoice_columns()
    {
        long ticketAId = await SeedClosedTicketAsync("A");
        await SeedTicketInvoiceAsync(ticketAId, "Thu Ngân A");
        _ctx.EInvoices.Add(new EInvoice
        {
            TicketId = ticketAId,
            CustomerName = "Cty ABC",
            TaxCode = "0106026495",
            Status = EInvoiceStatus.Published,
            InvoiceNumber = 118,
            InvoiceSeries = "1C26MDT",
            BuyerType = EInvoiceBuyerType.Company,
            CreatedAt = _now,
            UpdatedAt = _now
        });
        await _ctx.SaveChangesAsync();

        var handler = new ListTickets.Handler(_ctx);
        var result = await handler.Handle(new ListTickets.Query(null, null, null, null, null, null, null), default);

        var row = result.Value.Items.Single(t => t.TicketId == ticketAId);
        row.EInvoiceNumber.Should().Be(118);
        row.EInvoiceSeries.Should().Be("1C26MDT");
        row.EInvoiceStatus.Should().Be(EInvoiceStatus.Published);
        row.EInvoiceTaxCode.Should().Be("0106026495");
    }

    [Fact]
    public async Task Ticket_without_einvoice_has_null_invoice_columns()
    {
        long ticketBId = await SeedClosedTicketAsync("B");
        await SeedTicketInvoiceAsync(ticketBId, "Thu Ngân B");

        var handler = new ListTickets.Handler(_ctx);
        var result = await handler.Handle(new ListTickets.Query(null, null, null, null, null, null, null), default);

        var row = result.Value.Items.Single(t => t.TicketId == ticketBId);
        row.EInvoiceNumber.Should().BeNull();
        row.EInvoiceStatus.Should().BeNull();
    }

    [Fact]
    public async Task Money_columns_are_projected()
    {
        long ticketAId = await SeedClosedTicketAsync(
            "C", subtotal: 100000, vatAmount: 8000, serviceChargeAmount: 5000);
        await SeedTicketInvoiceAsync(ticketAId, "Thu Ngân A");

        var handler = new ListTickets.Handler(_ctx);
        var result = await handler.Handle(new ListTickets.Query(null, null, null, null, null, null, null), default);

        var row = result.Value.Items.Single(t => t.TicketId == ticketAId);
        row.Subtotal.Should().Be(100000m);
        row.VatAmount.Should().Be(8000m);
        row.ServiceChargeAmount.Should().Be(5000m);
        row.ClosedByName.Should().Be("Thu Ngân A");
    }

    // ==================== Seed helpers ====================

    private async Task<long> SeedClosedTicketAsync(
        string suffix, decimal subtotal = 100, decimal vatAmount = 0, decimal serviceChargeAmount = 0)
    {
        var counter = new Counter { Name = "Q1-" + suffix, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { CounterId = counter.Id, Name = "Khu A-" + suffix, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { AreaId = area.Id, Code = "B01-" + suffix, SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Tables.Add(table);
        await _ctx.SaveChangesAsync();

        var shift = new Shift { Code = "S_MORNING-" + suffix, Name = "Morning", BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();

        var role = new Role { Code = "OWNER-" + suffix, Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Roles.Add(role);
        await _ctx.SaveChangesAsync();

        var staff = new StaffAccount { Username = "o_" + suffix, PasswordHash = "x", FullName = "Owner", RoleId = role.Id, IsActive = true, IsLocked = false, CreatedAt = _now, UpdatedAt = _now };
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
            Code = "T-" + suffix, CounterId = counter.Id, AreaId = area.Id, TableId = table.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Status = TicketStatus.Closed, GuestCount = 2,
            Subtotal = subtotal, VatAmount = vatAmount, ServiceChargeAmount = serviceChargeAmount,
            TotalAmount = subtotal + vatAmount + serviceChargeAmount,
            OpenedAt = _now.AddHours(-1), ClosedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }

    private async Task SeedTicketInvoiceAsync(long ticketId, string closedByName)
    {
        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);

        var snap = new TicketInvoice
        {
            TicketId = ticket.Id, TicketCode = ticket.Code,
            CounterId = ticket.CounterId, AreaId = ticket.AreaId, ShiftId = ticket.ShiftId,
            TableId = ticket.TableId, TableCode = "B01", GuestCount = ticket.GuestCount,
            ClosedByName = closedByName,
            Subtotal = ticket.Subtotal, VatAmount = ticket.VatAmount, TotalAmount = ticket.TotalAmount,
            DiscountAmount = 0,
            OpenedAt = ticket.OpenedAt, ClosedAt = ticket.ClosedAt ?? _now, CreatedAt = _now
        };
        _ctx.TicketInvoices.Add(snap);
        await _ctx.SaveChangesAsync();
    }
}
