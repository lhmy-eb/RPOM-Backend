using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Printing;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.CloseTicket;
using Rpom.Application.Cashier.UpdateTicketBuyer;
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

public sealed class UpdateTicketBuyerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private IDateTimeProvider _clock = null!;
    private ICurrentStaff _currentStaff = null!;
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
            .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        _now = DateTime.UtcNow;
        _clock = Substitute.For<IDateTimeProvider>();
        _clock.UtcNow.Returns(_now);
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    // ==================== UpdateTicketBuyer tests ====================

    [Fact]
    public async Task UpdateTicketBuyer_OnOpenTicket_SavesBuyerInfo()
    {
        var ticket = await SeedOpenTicketAsync();

        var handler = new UpdateTicketBuyer.Handler(_ctx, _clock, _currentStaff);
        var result = await handler.Handle(new UpdateTicketBuyer.Command(
            ticket.Id, "Cong ty ABC", "0123456789", "123 Le Loi", "abc@test.com", "0901234567", null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.BuyerType.Should().Be("COMPANY");

        var persisted = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
        persisted.BuyerCustomerName.Should().Be("Cong ty ABC");
        persisted.BuyerTaxCode.Should().Be("0123456789");
        persisted.BuyerAddress.Should().Be("123 Le Loi");
        persisted.BuyerEmail.Should().Be("abc@test.com");
        persisted.BuyerPhoneNumber.Should().Be("0901234567");
        persisted.BuyerType.Should().Be("COMPANY");
    }

    [Fact]
    public async Task UpdateTicketBuyer_WithoutTaxCode_SetsIndividual()
    {
        var ticket = await SeedOpenTicketAsync();

        var handler = new UpdateTicketBuyer.Handler(_ctx, _clock, _currentStaff);
        var result = await handler.Handle(new UpdateTicketBuyer.Command(
            ticket.Id, "Nguyen Van A", null, null, null, null, "012345678901"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.BuyerType.Should().Be("INDIVIDUAL");

        var persisted = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticket.Id);
        persisted.BuyerCustomerName.Should().Be("Nguyen Van A");
        persisted.BuyerTaxCode.Should().BeNull();
        persisted.BuyerCccd.Should().Be("012345678901");
        persisted.BuyerType.Should().Be("INDIVIDUAL");
    }

    [Fact]
    public async Task UpdateTicketBuyer_OnClosedTicket_ReturnsNotOpen()
    {
        var ticket = await SeedOpenTicketAsync();
        ticket.Status = TicketStatus.Closed;
        ticket.ClosedAt = _now;
        await _ctx.SaveChangesAsync();

        var handler = new UpdateTicketBuyer.Handler(_ctx, _clock, _currentStaff);
        var result = await handler.Handle(new UpdateTicketBuyer.Command(
            ticket.Id, "Cong ty ABC", "0123456789", null, null, null, null),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.NotOpen");
    }

    [Fact]
    public async Task UpdateTicketBuyer_NonExistentTicket_ReturnsNotFound()
    {
        var handler = new UpdateTicketBuyer.Handler(_ctx, _clock, _currentStaff);
        var result = await handler.Handle(new UpdateTicketBuyer.Command(
            99999, "Test", null, null, null, null, null),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Ticket.NotFound");
    }

    // ==================== CloseTicket buyer copy tests ====================

    [Fact]
    public async Task CloseTicket_WithBuyerInfo_CopiesToEInvoice()
    {
        var ticket = await SeedOpenTicketAsync();

        // Set buyer info on ticket
        ticket.BuyerCustomerName = "Cong ty XYZ";
        ticket.BuyerTaxCode = "0987654321";
        ticket.BuyerAddress = "456 Nguyen Hue";
        ticket.BuyerEmail = "xyz@test.com";
        ticket.BuyerPhoneNumber = "0909876543";
        ticket.BuyerType = "COMPANY";
        await _ctx.SaveChangesAsync();

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceEnabled, Arg.Any<CancellationToken>()).Returns("true");
        config.GetAsync(ConfigCodes.EInvoicePublishDelayMinutes, Arg.Any<CancellationToken>()).Returns("5");

        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var versionService = Substitute.For<IVersionService>();
        var printEnqueuer = Substitute.For<IPrintJobEnqueuer>();

        var handler = new CloseTicket.Handler(_ctx, _currentStaff, _clock, guard, versionService, printEnqueuer, config,
            TicketTableTestDoubles.RowLock(_ctx));
        var result = await handler.Handle(new CloseTicket.Command(ticket.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var einvoice = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticket.Id);
        einvoice.CustomerName.Should().Be("Cong ty XYZ");
        einvoice.TaxCode.Should().Be("0987654321");
        einvoice.Address.Should().Be("456 Nguyen Hue");
        einvoice.Email.Should().Be("xyz@test.com");
        einvoice.PhoneNumber.Should().Be("0909876543");
        einvoice.BuyerType.Should().Be(EInvoiceBuyerType.Company);
    }

    [Fact]
    public async Task CloseTicket_WithoutBuyerInfo_DefaultsToWalkIn()
    {
        var ticket = await SeedOpenTicketAsync();
        // No buyer info set — all NULL

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceEnabled, Arg.Any<CancellationToken>()).Returns("true");
        config.GetAsync(ConfigCodes.EInvoicePublishDelayMinutes, Arg.Any<CancellationToken>()).Returns("5");

        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var versionService = Substitute.For<IVersionService>();
        var printEnqueuer = Substitute.For<IPrintJobEnqueuer>();

        var handler = new CloseTicket.Handler(_ctx, _currentStaff, _clock, guard, versionService, printEnqueuer, config,
            TicketTableTestDoubles.RowLock(_ctx));
        var result = await handler.Handle(new CloseTicket.Command(ticket.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var einvoice = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticket.Id);
        einvoice.CustomerName.Should().Be("Khách lẻ");
        einvoice.TaxCode.Should().BeNull();
        einvoice.BuyerType.Should().Be(EInvoiceBuyerType.Individual);
    }

    // ==================== Seed helper ====================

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
            Code = "T-BUYER-1", CounterId = counter.Id, AreaId = area.Id,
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
