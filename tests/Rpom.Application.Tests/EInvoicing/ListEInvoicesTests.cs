using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.EInvoicing.ListEInvoices;
using Rpom.Domain.Access;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class ListEInvoicesTests : IAsyncLifetime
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
    public async Task Returns_all_invoices_with_money_and_mcqt()
    {
        await SeedTicketWithInvoiceAsync(
            "T-LIST-1A",
            status: EInvoiceStatus.Published,
            invoiceNumber: 118,
            mcqt: "M1-26-RV1DV-20000000420",
            taxCode: "0106026495",
            customerName: "Cty ABC",
            buyerType: EInvoiceBuyerType.Company);

        await SeedTicketWithInvoiceAsync(
            "T-LIST-1B",
            status: EInvoiceStatus.Pending,
            customerName: "Khách lẻ",
            buyerType: EInvoiceBuyerType.Individual);

        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(new ListEInvoices.Query(null, null, null, null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(2);

        var published = result.Value.Items.Single(i => i.Status == EInvoiceStatus.Published);
        published.InvoiceNumber.Should().Be(118);
        published.Mcqt.Should().Be("M1-26-RV1DV-20000000420");
        published.AmountWithoutVat.Should().Be(105000m);
        published.VatAmount.Should().Be(8400m);
        published.TotalAmount.Should().Be(113400m);
        published.CompanyName.Should().Be("Cty ABC");
    }

    [Fact]
    public async Task Money_invariant_holds_when_rounding_precision_differs_between_subtotal_and_vat()
    {
        // Real production row (ticket 77): Subtotal/DiscountAmount round to 2dp, VatAmount/TotalAmount
        // round to 0dp — forward-computing AmountWithoutVat = Subtotal - Discount + SC breaks the
        // AmountWithoutVat + VatAmount == TotalAmount invariant MInvoice validates. Backwards derivation
        // (TotalAmount - VatAmount) must hold exactly.
        long ticketId = await SeedTicketWithInvoiceAsync(
            "T-LIST-4A",
            status: EInvoiceStatus.Published,
            invoiceNumber: 121,
            mcqt: "M1-26-RV1DV-20000000423",
            taxCode: null,
            customerName: "Khách lẻ",
            buyerType: EInvoiceBuyerType.Individual,
            subtotal: 2554000m, discountAmount: 100000m, serviceChargeAmount: 0m,
            vatAmount: 196320m, totalAmount: 2650321m);

        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(new ListEInvoices.Query(null, null, null, null), default);

        result.IsSuccess.Should().BeTrue();
        var row = result.Value.Items.Single(i => i.TicketId == ticketId);
        row.VatAmount.Should().Be(196320m);
        row.TotalAmount.Should().Be(2650321m);
        row.AmountWithoutVat.Should().Be(2454001m);
        (row.AmountWithoutVat + row.VatAmount).Should().Be(row.TotalAmount);
    }

    [Fact]
    public async Task Filters_by_status()
    {
        await SeedTicketWithInvoiceAsync(
            "T-LIST-2A",
            status: EInvoiceStatus.Published,
            invoiceNumber: 119,
            mcqt: "M1-26-RV1DV-20000000421",
            taxCode: "0106026496",
            customerName: "Cty XYZ",
            buyerType: EInvoiceBuyerType.Company);

        await SeedTicketWithInvoiceAsync(
            "T-LIST-2B",
            status: EInvoiceStatus.Pending,
            customerName: "Khách lẻ",
            buyerType: EInvoiceBuyerType.Individual);

        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(new ListEInvoices.Query(null, null, null, EInvoiceStatus.Pending), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.TotalCount.Should().Be(1);
        result.Value.Items.Single().Status.Should().Be(EInvoiceStatus.Pending);
    }

    [Fact]
    public async Task Search_matches_tax_code()
    {
        await SeedTicketWithInvoiceAsync(
            "T-LIST-3A",
            status: EInvoiceStatus.Published,
            invoiceNumber: 120,
            mcqt: "M1-26-RV1DV-20000000422",
            taxCode: "0106026495",
            customerName: "Cty ABC",
            buyerType: EInvoiceBuyerType.Company);

        await SeedTicketWithInvoiceAsync(
            "T-LIST-3B",
            status: EInvoiceStatus.Pending,
            customerName: "Khách lẻ",
            buyerType: EInvoiceBuyerType.Individual);

        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(new ListEInvoices.Query(null, null, "0106026495", null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle(i => i.TaxCode == "0106026495");
    }

    [Fact]
    public async Task Search_matches_invoice_number()
    {
        await SeedTicketWithInvoiceAsync(
            "T-LIST-5A",
            status: EInvoiceStatus.Published,
            invoiceNumber: 118,
            mcqt: "M1-26-RV1DV-20000000424",
            taxCode: "0106026497",
            customerName: "Cty DEF",
            buyerType: EInvoiceBuyerType.Company);

        await SeedTicketWithInvoiceAsync(
            "T-LIST-5B",
            status: EInvoiceStatus.Published,
            invoiceNumber: 200,
            mcqt: "M1-26-RV1DV-20000000425",
            taxCode: "0106026498",
            customerName: "Cty GHI",
            buyerType: EInvoiceBuyerType.Company);

        var handler = new ListEInvoices.Handler(_ctx);
        var result = await handler.Handle(new ListEInvoices.Query(null, null, "118", null), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Should().ContainSingle(i => i.InvoiceNumber == 118);
    }

    // ==================== Seed helper ====================

    private async Task<long> SeedTicketWithInvoiceAsync(
        string ticketCode,
        string status,
        string customerName,
        string buyerType,
        int? invoiceNumber = null,
        string? mcqt = null,
        string? taxCode = null,
        decimal subtotal = 100000m,
        decimal discountAmount = 0m,
        decimal serviceChargeAmount = 5000m,
        decimal vatAmount = 8400m,
        decimal totalAmount = 113400m)
    {
        var counter = new Counter { Name = "Q1-" + ticketCode, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { CounterId = counter.Id, Name = "Khu A-" + ticketCode, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { AreaId = area.Id, Code = "B01-" + ticketCode, SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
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
            Subtotal = subtotal, TotalAmount = totalAmount,
            OpenedAt = _now.AddHours(-1), ClosedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var snap = new TicketInvoice
        {
            TicketId = ticket.Id, TicketCode = ticket.Code,
            CounterId = counter.Id, AreaId = area.Id, ShiftId = shift.Id,
            TableId = table.Id, TableCode = table.Code,
            GuestCount = 2, WaiterName = "Staff", ClosedByName = "Staff",
            Subtotal = subtotal, DiscountAmount = discountAmount, ServiceChargeAmount = serviceChargeAmount,
            VatAmount = vatAmount, TotalAmount = totalAmount,
            OpenedAt = ticket.OpenedAt, ClosedAt = _now, CreatedAt = _now
        };
        _ctx.TicketInvoices.Add(snap);
        await _ctx.SaveChangesAsync();

        var einv = new EInvoice
        {
            TicketId = ticket.Id, CustomerName = customerName,
            Status = status, BuyerType = buyerType,
            InvoiceNumber = invoiceNumber, Mcqt = mcqt, TaxCode = taxCode,
            CreatedAt = _now, UpdatedAt = _now,
            PublishedAt = status == EInvoiceStatus.Published ? _now : null
        };
        _ctx.EInvoices.Add(einv);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }
}
