using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.User;
using Rpom.Application.EInvoicing.CancelEInvoice;
using Rpom.Application.EInvoicing.UpdateEInvoiceBuyer;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class EInvoiceUseCaseTests : IAsyncLifetime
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
    public async Task UpdateEInvoiceBuyer_with_tax_code_flips_buyer_type_to_company()
    {
        var (ticketId, staffId, staffName) = await SeedTicketWithInvoiceAsync("T-BUYER-1", EInvoiceStatus.Pending);

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(staffId);

        var handler = new UpdateEInvoiceBuyer.Handler(_ctx, clock, currentStaff);
        var command = new UpdateEInvoiceBuyer.Command(
            ticketId, "Cong Ty ABC", "0312345678", "123 Le Loi", "abc@x.com", "0909123456", null);

        Result<UpdateEInvoiceBuyer.Response> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.BuyerType.Should().Be(EInvoiceBuyerType.Company);

        var einv = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.BuyerType.Should().Be(EInvoiceBuyerType.Company);
        einv.TaxCode.Should().Be("0312345678");
        einv.CustomerName.Should().Be("Cong Ty ABC");

        var log = await _ctx.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityType == nameof(EInvoice) && a.EntityId == ticketId && a.Action == "UPDATE");
        log.ActorStaffAccountId.Should().Be(staffId);
        log.ActorFullName.Should().Be(staffName);
        log.Summary.Should().Contain("Cong Ty ABC");
    }

    [Fact]
    public async Task UpdateEInvoiceBuyer_when_published_returns_buyer_not_editable()
    {
        var (ticketId, staffId, _) = await SeedTicketWithInvoiceAsync("T-BUYER-2", EInvoiceStatus.Published);

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(staffId);

        var handler = new UpdateEInvoiceBuyer.Handler(_ctx, clock, currentStaff);
        var command = new UpdateEInvoiceBuyer.Command(
            ticketId, "Cong Ty ABC", "0312345678", null, null, null, null);

        Result<UpdateEInvoiceBuyer.Response> result = await handler.Handle(command, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(EInvoiceErrors.BuyerNotEditable);

        (await _ctx.AuditLogs.AnyAsync(a => a.EntityType == nameof(EInvoice) && a.EntityId == ticketId))
            .Should().BeFalse();
    }

    [Fact]
    public async Task CancelEInvoice_pending_becomes_cancelled_without_calling_gateway()
    {
        var (ticketId, staffId, staffName) = await SeedTicketWithInvoiceAsync("T-CANCEL-1", EInvoiceStatus.Pending);

        var gateway = Substitute.For<IEInvoiceGateway>();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(staffId);

        var handler = new CancelEInvoice.Handler(_ctx, gateway, clock, currentStaff);
        Result<CancelEInvoice.Response> result = await handler.Handle(new CancelEInvoice.Command(ticketId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EInvoiceStatus.Cancelled);

        var einv = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Cancelled);

        await gateway.DidNotReceiveWithAnyArgs().CancelAsync(default!, default);

        var log = await _ctx.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityType == nameof(EInvoice) && a.EntityId == ticketId && a.Action == "CANCEL");
        log.ActorStaffAccountId.Should().Be(staffId);
        log.ActorFullName.Should().Be(staffName);
        log.Summary.Should().Contain("PENDING");
    }

    [Fact]
    public async Task CancelEInvoice_published_calls_gateway_and_becomes_cancelled()
    {
        var (ticketId, staffId, staffName) = await SeedTicketWithInvoiceAsync("T-CANCEL-2", EInvoiceStatus.Published, invoiceGuid: "guid-123");

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.CancelAsync("guid-123", Arg.Any<CancellationToken>()).Returns(Result.Success());
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(staffId);

        var handler = new CancelEInvoice.Handler(_ctx, gateway, clock, currentStaff);
        Result<CancelEInvoice.Response> result = await handler.Handle(new CancelEInvoice.Command(ticketId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be(EInvoiceStatus.Cancelled);

        await gateway.Received(1).CancelAsync("guid-123", Arg.Any<CancellationToken>());

        var einv = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Cancelled);

        var log = await _ctx.AuditLogs.AsNoTracking()
            .SingleAsync(a => a.EntityType == nameof(EInvoice) && a.EntityId == ticketId && a.Action == "CANCEL");
        log.ActorStaffAccountId.Should().Be(staffId);
        log.ActorFullName.Should().Be(staffName);
        log.Summary.Should().Contain("PUBLISHED");
    }

    // ==================== Seed helpers ====================

    private async Task<(long TicketId, int StaffId, string StaffName)> SeedTicketWithInvoiceAsync(
        string ticketCode, string status, string? invoiceGuid = null)
    {
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { CounterId = counter.Id, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { AreaId = area.Id, Code = "B01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Tables.Add(table);
        await _ctx.SaveChangesAsync();

        var shift = new Shift { Code = "S_MORNING", Name = "Morning", BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();

        var role = new Role { Code = "OWNER", Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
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

        var snap = new TicketInvoice
        {
            TicketId = ticket.Id, TicketCode = ticket.Code,
            CounterId = counter.Id, AreaId = area.Id, ShiftId = shift.Id,
            TableId = table.Id, TableCode = table.Code,
            GuestCount = 2, WaiterName = "Staff", ClosedByName = "Staff",
            Subtotal = 100, VatAmount = 0, TotalAmount = 100, DiscountAmount = 0,
            OpenedAt = ticket.OpenedAt, ClosedAt = _now, CreatedAt = _now,
            Lines = new List<TicketInvoiceLine>
            {
                new()
                {
                    ItemId = 1, ItemCode = "HH001", ItemName = "Pho", UomCode = "PHAN", UomName = "Phan",
                    Quantity = 1, UnitPrice = 100, LineSubtotal = 100, TotalAmount = 100,
                    DisplayOrder = 1, CreatedAt = _now
                }
            }
        };
        _ctx.TicketInvoices.Add(snap);
        await _ctx.SaveChangesAsync();

        var einv = new EInvoice
        {
            TicketId = ticket.Id, CustomerName = "Khach le",
            Status = status, BuyerType = EInvoiceBuyerType.Individual,
            InvoiceGuid = invoiceGuid,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.EInvoices.Add(einv);
        await _ctx.SaveChangesAsync();

        return (ticket.Id, staff.Id, staff.FullName);
    }
}
