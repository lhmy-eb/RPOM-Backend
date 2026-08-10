using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Payments;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.CustomerDisplays.PollCustomerDisplayState;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.CustomerDisplays;

public sealed class PollCustomerDisplayStateTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private static readonly DateTime Now = new(2026, 8, 10, 12, 0, 0, DateTimeKind.Utc);
    private const string DisplayToken = "display-token";
    private const string ClientId = "kiosk-1";

    private int _staffId;
    private int _terminalId;
    private int _displayId;
    private long _ticketId;
    private int _qrPaymentMethodId;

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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock() => Clock(Now);

    private static IDateTimeProvider Clock(DateTime at)
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(at);
        return c;
    }

    private static IConfigValueService Config(int paidSplashSeconds = 5)
    {
        // GetStringAsync/GetIntAsync are extension methods over GetAsync — mock the raw getter.
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.CustomerDisplayIdleMediaUrl, Arg.Any<CancellationToken>())
            .Returns("https://idle.example/media.mp4");
        c.GetAsync(ConfigCodes.CustomerDisplayPaidSplashSeconds, Arg.Any<CancellationToken>())
            .Returns(paidSplashSeconds.ToString());
        return c;
    }

    private static IQrPaymentGateway Gateway(bool isConfigured = true)
    {
        var g = Substitute.For<IQrPaymentGateway>();
        g.IsConfigured.Returns(isConfigured);
        g.BuildReferenceCode(Arg.Any<long>()).Returns(ci => $"RPOM{ci.Arg<long>()}");
        g.BuildQrCode(Arg.Any<string>(), Arg.Any<decimal>())
            .Returns(ci => new QrCodeDescriptor(
                ci.ArgAt<string>(0), "https://qr.example/img", "0123456789", "MBBank", "NHA HANG RPOM",
                ci.ArgAt<decimal>(1)));
        return g;
    }

    private static IVersionService Version()
    {
        var v = Substitute.For<IVersionService>();
        v.BumpAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        return v;
    }

    private static IRoundingConfig Rc()
    {
        var rc = Substitute.For<IRoundingConfig>();
        rc.GetDigits(Arg.Any<string>()).Returns(2);
        return rc;
    }

    private PollCustomerDisplayState.Handler Handler(
        int paidSplashSeconds = 5, bool gatewayConfigured = true, DateTime? at = null) =>
        new(_ctx, Clock(at ?? Now), Config(paidSplashSeconds), Gateway(gatewayConfigured), Version(), Rc());

    // ---------- Idle ----------

    [Fact]
    public async Task Poll_NoPendingPayment_ReturnsIdleWithNoTicketSnapshot()
    {
        var result = await Handler().Handle(
            new PollCustomerDisplayState.Command(DisplayToken, ClientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Mode.Should().Be(PollCustomerDisplayState.Modes.Idle);
        result.Value.Qr.Should().BeNull();
        result.Value.Ticket.Should().BeNull();
        result.Value.IdleMediaUrl.Should().Be("https://idle.example/media.mp4");
    }

    // ---------- QR + ticket snapshot ----------

    [Fact]
    public async Task Poll_QrPending_TerminalOnTicketScreen_ReturnsQrModeWithTicketSnapshot()
    {
        await SeedPendingQrPaymentAsync(amount: 108_000m);

        var result = await Handler().Handle(
            new PollCustomerDisplayState.Command(DisplayToken, ClientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Mode.Should().Be(PollCustomerDisplayState.Modes.Qr);
        result.Value.Qr.Should().NotBeNull();
        result.Value.Qr!.Amount.Should().Be(108_000);

        result.Value.Ticket.Should().NotBeNull();
        result.Value.Ticket!.Info.TicketId.Should().Be(_ticketId);
        result.Value.Ticket.Info.TotalAmount.Should().Be(108_000m);
        result.Value.Ticket.Info.RemainingAmount.Should().Be(108_000m);

        result.Value.Ticket.ItemDetails.Should().ContainSingle();
        result.Value.Ticket.ItemDetails[0].ItemName.Should().Be("Phở bò");
        result.Value.Ticket.ItemDetails[0].TotalAmount.Should().Be(108_000m);

        result.Value.Ticket.Payment.Payments.Should().ContainSingle(p => p.Status == TicketPaymentStatus.Pending);
        result.Value.Ticket.Payment.HasPendingPayment.Should().BeTrue();
    }

    [Fact]
    public async Task Poll_QrPending_TerminalNotOnTicketScreen_ReturnsIdleWithNoTicketSnapshot()
    {
        await SeedPendingQrPaymentAsync(amount: 108_000m);
        var terminal = await _ctx.PosTerminals.FirstAsync(t => t.Id == _terminalId);
        terminal.IsOnTicketScreen = false;
        await _ctx.SaveChangesAsync();

        var result = await Handler().Handle(
            new PollCustomerDisplayState.Command(DisplayToken, ClientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Mode.Should().Be(PollCustomerDisplayState.Modes.Idle);
        result.Value.Qr.Should().BeNull();
        result.Value.Ticket.Should().BeNull();

        // The payment itself is untouched — still pending, just hidden while the cashier is elsewhere.
        var payment = await _ctx.TicketPaymentDetails.AsNoTracking().SingleAsync(p => p.TicketId == _ticketId);
        payment.Status.Should().Be(TicketPaymentStatus.Pending);
    }

    [Fact]
    public async Task Poll_QrExpired_AutoCancelsAndReturnsIdleWithNoTicketSnapshot()
    {
        await SeedPendingQrPaymentAsync(amount: 108_000m, expiresAt: Now.AddMinutes(-1));

        var result = await Handler().Handle(
            new PollCustomerDisplayState.Command(DisplayToken, ClientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Mode.Should().Be(PollCustomerDisplayState.Modes.Idle);
        result.Value.Ticket.Should().BeNull();

        var payment = await _ctx.TicketPaymentDetails.AsNoTracking().SingleAsync(p => p.TicketId == _ticketId);
        payment.Status.Should().Be(TicketPaymentStatus.Cancelled);
    }

    // ---------- Paid splash ----------

    [Fact]
    public async Task Poll_RecentlyPaid_ReturnsPaidModeWithNoTicketSnapshot()
    {
        var payment = new TicketPaymentDetail
        {
            TicketId = _ticketId, PaymentMethodId = _qrPaymentMethodId, Amount = 108_000m,
            Status = TicketPaymentStatus.Success, ProcessedAt = Now.AddSeconds(-2),
            ProcessedByStaffId = _staffId, PosTerminalId = _terminalId,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.TicketPaymentDetails.Add(payment);
        await _ctx.SaveChangesAsync();

        var result = await Handler().Handle(
            new PollCustomerDisplayState.Command(DisplayToken, ClientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Mode.Should().Be(PollCustomerDisplayState.Modes.Paid);
        result.Value.Paid.Should().NotBeNull();
        result.Value.Ticket.Should().BeNull();
    }

    // ---------- Seed helpers ----------

    private async Task SeedPendingQrPaymentAsync(decimal amount, DateTime? expiresAt = null)
    {
        _ctx.TicketPaymentDetails.Add(new TicketPaymentDetail
        {
            TicketId = _ticketId, PaymentMethodId = _qrPaymentMethodId, Amount = amount,
            Status = TicketPaymentStatus.Pending, ProcessedByStaffId = _staffId,
            PosTerminalId = _terminalId, ExpiresAt = expiresAt,
            CreatedAt = Now, UpdatedAt = Now
        });

        var ticket = await _ctx.Tickets.FirstAsync(t => t.Id == _ticketId);
        ticket.TotalAmount = amount;
        ticket.Subtotal = amount;
        await _ctx.SaveChangesAsync();
    }

    private async Task SeedAsync()
    {
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { Name = "Khu A", CounterId = counter.Id, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { Code = "B01", AreaId = area.Id, SeatCount = 4, Status = TableStatus.Occupied, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Tables.Add(table);
        await _ctx.SaveChangesAsync();

        var shift = new Shift { Code = "S_MORNING", Name = "Ca sáng", BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();

        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Roles.Add(role);
        await _ctx.SaveChangesAsync();

        var staff = new StaffAccount { Username = "cashier1", PasswordHash = "x", FullName = "Nguyen Van A", RoleId = role.Id, IsActive = true, IsLocked = false, CreatedAt = Now, UpdatedAt = Now };
        _ctx.StaffAccounts.Add(staff);
        await _ctx.SaveChangesAsync();
        _staffId = staff.Id;

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id, OpenedAt = Now.AddHours(-2),
            OpeningCash = 1_000_000, Status = CashDrawerStatus.Open,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();

        var qrMethod = new PaymentMethod { Code = PaymentMethodCodes.Qr, Name = "QR SePay", DisplayOrder = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.PaymentMethods.Add(qrMethod);
        await _ctx.SaveChangesAsync();
        _qrPaymentMethodId = qrMethod.Id;

        var terminal = new PosTerminal { Name = "POS-1", DeviceToken = "terminal-token", IsOnTicketScreen = true, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.PosTerminals.Add(terminal);
        await _ctx.SaveChangesAsync();
        _terminalId = terminal.Id;

        var display = new CustomerDisplay
        {
            PosTerminalId = terminal.Id, Name = "Display-1", DeviceToken = DisplayToken,
            ActivatedClientId = ClientId, ActivatedAt = Now, IsActive = true, CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.CustomerDisplays.Add(display);
        await _ctx.SaveChangesAsync();
        _displayId = display.Id;

        var ticket = new Ticket
        {
            Code = "T-001", CounterId = counter.Id, AreaId = area.Id, TableId = table.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Status = TicketStatus.Open, GuestCount = 2,
            OpenedAt = Now.AddMinutes(-20), CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();
        _ticketId = ticket.Id;

        var uom = new Uom { Code = "phan", Name = "Phần", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Uoms.Add(uom);
        await _ctx.SaveChangesAsync();

        var item = new Item { Code = "PHO", Name = "Phở bò", BaseUom = uom, VatPercent = 8m, IsStockable = false, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Items.Add(item);
        await _ctx.SaveChangesAsync();

        _ctx.TicketItemSums.Add(new TicketItemSum
        {
            TicketId = ticket.Id, ItemId = item.Id, ItemCode = item.Code, ItemName = item.Name,
            UomId = uom.Id, UomCode = uom.Code, UomName = uom.Name,
            UnitPrice = 50_000m, VatPercent = 8m,
            TotalQuantity = 2, TotalLineSubtotal = 100_000m, TotalAmount = 108_000m,
            DisplayOrder = 1, CreatedAt = Now, UpdatedAt = Now
        });
        await _ctx.SaveChangesAsync();
    }
}
