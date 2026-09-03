using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.CloseTicket;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class CloseTicketEInvoiceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private IDateTimeProvider _clock = null!;
    private ICurrentStaff _currentStaff = null!;
    private ITableOperationGuard _guard = null!;
    private IVersionService _versionService = null!;
    private IPrintJobEnqueuer _printEnqueuer = null!;
    private DateTime _now;
    private int _staffId;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        _now = DateTime.UtcNow;
        _clock = Substitute.For<IDateTimeProvider>();
        _clock.UtcNow.Returns(_now);

        _guard = Substitute.For<ITableOperationGuard>();
        _guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        _versionService = Substitute.For<IVersionService>();
        _printEnqueuer = Substitute.For<IPrintJobEnqueuer>();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task CloseTicket_WhenEInvoiceEnabled_CreatesPendingEInvoiceWithScheduledPublish()
    {
        var ticket = await SeedOpenTicketAsync();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceEnabled, Arg.Any<CancellationToken>()).Returns("true");
        config.GetAsync(ConfigCodes.EInvoicePublishDelayMinutes, Arg.Any<CancellationToken>()).Returns("5");

        var handler = new CloseTicket.Handler(_ctx, _currentStaff, _clock, _guard, _versionService, _printEnqueuer, config,
            TicketTableTestDoubles.RowLock(_ctx));
        var result = await handler.Handle(new CloseTicket.Command(ticket.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var persistedTicket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
        persistedTicket.ClosedAt.Should().NotBeNull();

        var eInvoices = await _ctx.EInvoices.AsNoTracking().Where(e => e.TicketId == ticket.Id).ToListAsync();
        eInvoices.Should().ContainSingle();

        var einvoice = eInvoices[0];
        einvoice.Status.Should().Be(EInvoiceStatus.Pending);
        einvoice.CustomerName.Should().Be("Khách lẻ");
        einvoice.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
        einvoice.ScheduledPublishAt.Should().Be(persistedTicket.ClosedAt!.Value.AddMinutes(5));
    }

    [Fact]
    public async Task CloseTicket_WhenEInvoiceDisabled_DoesNotCreateEInvoice()
    {
        var ticket = await SeedOpenTicketAsync();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceEnabled, Arg.Any<CancellationToken>()).Returns("false");

        var handler = new CloseTicket.Handler(_ctx, _currentStaff, _clock, _guard, _versionService, _printEnqueuer, config,
            TicketTableTestDoubles.RowLock(_ctx));
        var result = await handler.Handle(new CloseTicket.Command(ticket.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var eInvoices = await _ctx.EInvoices.AsNoTracking().Where(e => e.TicketId == ticket.Id).ToListAsync();
        eInvoices.Should().BeEmpty();
    }

    [Fact]
    public async Task CloseTicket_SnapshotsServiceChargeVatRateAndVatComponents()
    {
        var ticket = await SeedOpenTicketAsync();
        ticket.Subtotal = 200000m;
        ticket.ServiceChargePercent = 5m;
        ticket.ServiceChargeAmount = 8010m;
        ticket.ServiceChargeVatPercent = 8m;
        ticket.VatAmount = 16641m;
        ticket.TotalAmount = 224651m;
        ticket.PaidAmount = 224651m;

        var uom = new Rpom.Domain.Menu.Uom
        {
            Code = "phan", Name = "Phần", IsActive = true,
            CreatedAt = _now, UpdatedAt = _now
        };
        var item = new Rpom.Domain.Menu.Item
        {
            Code = "MON01", Name = "Món 1", BaseUom = uom,
            VatPercent = 8m, IsActive = true,
            CreatedAt = _now, UpdatedAt = _now
        };
        var sum = new TicketItemSum
        {
            Ticket = ticket,
            Item = item,
            Uom = uom,
            ItemCode = item.Code,
            ItemName = item.Name,
            UomCode = uom.Code,
            UomName = uom.Name,
            UnitPrice = 200000m,
            TotalQuantity = 1m,
            TotalLineSubtotal = 200000m,
            ServiceChargePercent = 5m,
            TotalServiceCharge = 8010m,
            VatPercent = 8m,
            ServiceChargeVatPercent = 8m,
            TotalVatItem = 16000m,
            TotalVatSc = 641m,
            TotalVat = 16641m,
            TotalAmount = 224651m,
            DisplayOrder = 1,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _ctx.AddRange(uom, item, sum);
        await _ctx.SaveChangesAsync();

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceEnabled, Arg.Any<CancellationToken>()).Returns("false");
        var handler = new CloseTicket.Handler(
            _ctx, _currentStaff, _clock, _guard, _versionService, _printEnqueuer, config,
            TicketTableTestDoubles.RowLock(_ctx));

        Result<CloseTicket.Response> result = await handler.Handle(
            new CloseTicket.Command(ticket.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        TicketInvoice invoice = await _ctx.TicketInvoices
            .AsNoTracking()
            .Include(x => x.Lines)
            .SingleAsync(x => x.TicketId == ticket.Id);
        invoice.ServiceChargeAmount.Should().Be(8010m);
        invoice.ServiceChargeVatPercent.Should().Be(8m);
        TicketInvoiceLine line = invoice.Lines.Should().ContainSingle().Subject;
        line.VatItemAmount.Should().Be(16000m);
        line.VatScAmount.Should().Be(641m);
        line.VatAmount.Should().Be(line.VatItemAmount + line.VatScAmount);
    }

    [Fact] // overpaid ticket must not close — the refund obligation dies with the OPEN status
    public async Task CloseTicket_WhenCustomerOverpaid_IsRejected()
    {
        var ticket = await SeedOpenTicketAsync();

        // Mirrors "paid in full, then a discount lowered the total".
        ticket.PaidAmount = ticket.TotalAmount + 115950m;
        await _ctx.SaveChangesAsync();

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceEnabled, Arg.Any<CancellationToken>()).Returns("false");

        var handler = new CloseTicket.Handler(_ctx, _currentStaff, _clock, _guard, _versionService, _printEnqueuer, config,
            TicketTableTestDoubles.RowLock(_ctx));
        var result = await handler.Handle(new CloseTicket.Command(ticket.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.RefundOutstanding");

        var persisted = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
        persisted.Status.Should().Be(TicketStatus.Open);
        persisted.ClosedAt.Should().BeNull();
    }

    // ==================== Seed helpers ====================

    private async Task<Ticket> SeedOpenTicketAsync()
    {
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { Name = "Khu A", CounterId = counter.Id, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { Code = "B01", AreaId = area.Id, SeatCount = 4, Status = TableStatus.Occupied, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Tables.Add(table);
        await _ctx.SaveChangesAsync();

        var shift = new Shift { Code = "S_MORNING", Name = "S_MORNING", BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();

        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.Roles.Add(role);
        await _ctx.SaveChangesAsync();

        var staff = new StaffAccount { Username = "cashier1", FullName = "Nguyen Van A", PasswordHash = "hash", RoleId = role.Id, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        _ctx.StaffAccounts.Add(staff);
        await _ctx.SaveChangesAsync();
        _staffId = staff.Id;

        _currentStaff = Substitute.For<ICurrentStaff>();
        _currentStaff.StaffAccountId.Returns(_staffId);

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id, OpenedAt = _now.AddHours(-2),
            OpeningCash = 1000000, Status = CashDrawerStatus.Open,
            CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = "T-EINV-1", CounterId = counter.Id, AreaId = area.Id,
            TableId = table.Id, CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Status = TicketStatus.Open, GuestCount = 2,
            Subtotal = 200000, TotalAmount = 216000, PaidAmount = 216000,
            OpenedAt = _now.AddHours(-1), CreatedAt = _now, UpdatedAt = _now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        return ticket;
    }
}
