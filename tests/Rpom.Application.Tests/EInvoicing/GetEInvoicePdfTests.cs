using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.EInvoicing.GetEInvoicePdf;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class GetEInvoicePdfTests : IAsyncLifetime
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
    public async Task Published_invoice_returns_pdf_bytes()
    {
        long ticketAId = await SeedTicketWithInvoiceAsync(
            "T-PDF-1", status: EInvoiceStatus.Published, invoiceGuid: "guid-1");
        string keyApi = await KeyApiOfAsync(ticketAId);

        // The stub answers only for the row's stored key: recomputing it from the ticket id — the
        // collision that made MInvoice return another environment's invoice — fails this test.
        keyApi.Should().NotBe(ticketAId.ToString());
        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.GetPdfAsync("guid-1", keyApi, Arg.Any<CancellationToken>())
            .Returns(Result.Success(new byte[] { 1, 2, 3 }));

        var handler = new GetEInvoicePdf.Handler(_ctx, gateway);
        var result = await handler.Handle(new GetEInvoicePdf.Query(ticketAId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Equal(new byte[] { 1, 2, 3 });
    }

    [Fact]
    public async Task Pending_invoice_returns_NotPublished()
    {
        long ticketBId = await SeedTicketWithInvoiceAsync(
            "T-PDF-2", status: EInvoiceStatus.Pending, invoiceGuid: null);

        var gateway = Substitute.For<IEInvoiceGateway>();

        var handler = new GetEInvoicePdf.Handler(_ctx, gateway);
        var result = await handler.Handle(new GetEInvoicePdf.Query(ticketBId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(EInvoiceErrors.NotPublished);

        await gateway.DidNotReceiveWithAnyArgs().GetPdfAsync(default!, default!, default);
    }

    // ==================== Seed helpers ====================

    private async Task<string> KeyApiOfAsync(long ticketId) =>
        await _ctx.EInvoices.Where(e => e.TicketId == ticketId).Select(e => e.KeyApi).SingleAsync();


    private async Task<long> SeedTicketWithInvoiceAsync(
        string ticketCode, string status, string? invoiceGuid)
    {
        var counter = new Counter { Name = "Q1-" + ticketCode, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { CounterId = counter.Id, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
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
            Subtotal = 100, TotalAmount = 100,
            OpenedAt = _now.AddHours(-1), ClosedAt = _now,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var einv = new EInvoice
        {
            TicketId = ticket.Id, CustomerName = "Khách lẻ",
            Status = status, BuyerType = EInvoiceBuyerType.Individual,
            InvoiceGuid = invoiceGuid,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.EInvoices.Add(einv);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }
}
