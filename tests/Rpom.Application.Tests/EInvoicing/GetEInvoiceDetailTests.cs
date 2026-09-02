using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.EInvoicing.GetEInvoiceDetail;
using Rpom.Application.EInvoicing;
using Rpom.Domain.Access;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class GetEInvoiceDetailTests : IAsyncLifetime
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
    public async Task Returns_header_and_lines()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-001");

        var handler = new GetEInvoiceDetail.Handler(_ctx, TestClock());
        var result = await handler.Handle(new GetEInvoiceDetail.Query(ticketId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Header.TicketCode.Should().Be("T-001");
        result.Value.Header.TableCode.Should().Be("B1");
        result.Value.Header.Mcqt.Should().Be("M1-26-TEST");
        result.Value.Header.Status.Should().Be(EInvoiceStatus.Published);
        result.Value.Header.AmountWithoutVat.Should().Be(105000m);

        result.Value.Lines.Should().HaveCount(2);
        var line = result.Value.Lines[0];
        line.ItemName.Should().Be("Phở");
        line.AmountWithoutVat.Should().Be(100000m);
        line.VatAmount.Should().Be(8000m);
        line.VatPercent.Should().Be(8m);

        var serviceCharge = result.Value.Lines[1];
        serviceCharge.ItemCode.Should().Be("SERVICE_CHARGE");
        serviceCharge.ItemName.Should().Be("Phí phục vụ");
        serviceCharge.AmountWithoutVat.Should().Be(5000m);
        serviceCharge.VatAmount.Should().Be(400m);
        result.Value.Lines.Sum(x => x.TotalAmount).Should().Be(result.Value.Header.TotalAmount);

        TicketInvoice snapshot = await _ctx.TicketInvoices.AsNoTracking()
            .SingleAsync(x => x.TicketId == ticketId);
        List<TicketInvoiceLine> snapshotLines = await _ctx.TicketInvoiceLines.AsNoTracking()
            .Where(x => x.TicketInvoiceId == snapshot.Id)
            .OrderBy(x => x.DisplayOrder)
            .ToListAsync();
        EInvoice einvoice = await _ctx.EInvoices.AsNoTracking().SingleAsync(x => x.TicketId == ticketId);
        var payload = EInvoicePayloadBuilder.Build(
            einvoice, snapshot, snapshotLines, "1C25MYY", "TM/CK", new DateOnly(2026, 1, 15)).Value;

        result.Value.Lines.Select(x => new
            {
                x.ItemCode, x.ItemName, x.UomName, x.Quantity, x.UnitPrice, x.VatPercent,
                x.AmountWithoutVat, x.VatAmount, x.TotalAmount, Order = x.DisplayOrder
            })
            .Should().Equal(payload.Lines.Select(x => new
            {
                x.ItemCode, x.ItemName, x.UnitName, x.Quantity, x.UnitPrice,
                VatPercent = decimal.Parse(x.TaxRateCode),
                x.AmountWithoutVat, x.VatAmount, x.TotalAmount, Order = x.Ordinal
            }).Select(x => new
            {
                x.ItemCode, x.ItemName, UomName = x.UnitName, x.Quantity, x.UnitPrice, x.VatPercent,
                x.AmountWithoutVat, x.VatAmount, x.TotalAmount, x.Order
            }));
    }

    [Fact]
    public async Task Money_invariant_holds_when_rounding_precision_differs_between_subtotal_and_vat()
    {
        // Real production row (ticket 77): Subtotal/DiscountAmount round to 2dp, VatAmount/TotalAmount
        // round to 0dp — forward-computing AmountWithoutVat = Subtotal - Discount + SC breaks the
        // AmountWithoutVat + VatAmount == TotalAmount invariant MInvoice validates. Backwards derivation
        // (TotalAmount - VatAmount) must hold exactly at both header and line level.
        long ticketId = await SeedTicketWithInvoiceAsync(
            "T-003",
            subtotal: 2554000m, discountAmount: 100000m, serviceChargeAmount: 0m,
            vatAmount: 196320m, totalAmount: 2650321m);

        var handler = new GetEInvoiceDetail.Handler(_ctx, TestClock());
        var result = await handler.Handle(new GetEInvoiceDetail.Query(ticketId), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Header.VatAmount.Should().Be(196320m);
        result.Value.Header.TotalAmount.Should().Be(2650321m);
        result.Value.Header.AmountWithoutVat.Should().Be(2454001m);
        (result.Value.Header.AmountWithoutVat + result.Value.Header.VatAmount).Should().Be(result.Value.Header.TotalAmount);

        var line = result.Value.Lines[0];
        (line.AmountWithoutVat + line.VatAmount).Should().Be(line.TotalAmount);
    }

    [Fact]
    public async Task Ticket_without_einvoice_returns_NotFound()
    {
        long ticketId = await SeedTicketWithoutInvoiceAsync("T-002");

        var handler = new GetEInvoiceDetail.Handler(_ctx, TestClock());
        var result = await handler.Handle(new GetEInvoiceDetail.Query(ticketId), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(EInvoiceErrors.NotFound);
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

        var einv = new EInvoice
        {
            TicketId = ticket.Id, CustomerName = "Cty ABC",
            Status = EInvoiceStatus.Published, BuyerType = EInvoiceBuyerType.Company,
            TaxCode = "0106026495",
            InvoiceNumber = 118, Mcqt = "M1-26-TEST", LookupCode = "B983",
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.EInvoices.Add(einv);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }

    private async Task<long> SeedTicketWithoutInvoiceAsync(string ticketCode)
    {
        var (_, _, _, _, _, _, ticket) = await SeedTicketBaseAsync(ticketCode);
        return ticket.Id;
    }

    private static IDateTimeProvider TestClock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(new DateTime(2026, 8, 10, 12, 0, 0, DateTimeKind.Utc));
        return clock;
    }
}
