using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Payments.CreateCashPayment;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Pricing;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Payments;

/// <summary>
///     ChangeAmount means "cash handed back at the counter for this transaction". A refund
///     transaction (Amount = 0, ReceivedAmount &lt; 0) is not change, so it must leave the field
///     alone — it prints on the bill via GetPrintData and is copied onto TicketInvoice on close.
/// </summary>
public sealed class CreateCashPaymentChangeAmountTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private IDateTimeProvider _clock = null!;
    private ICurrentStaff _currentStaff = null!;
    private IVersionService _versionService = null!;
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
        _clock = Substitute.For<IDateTimeProvider>();
        _clock.UtcNow.Returns(_now);
        _versionService = Substitute.For<IVersionService>();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private CreateCashPayment.Handler BuildHandler() =>
        new(_ctx, _currentStaff, new RefreshPaymentTotalsService(_ctx, _clock), _clock, _versionService);

    [Fact] // baseline: a genuine overpayment records the change and a paired negative line
    public async Task Pay_WhenCustomerHandsOverMore_RecordsChangeAmount()
    {
        long ticketId = await SeedOpenTicketAsync(total: 100_000m);

        var result = await BuildHandler().Handle(
            new CreateCashPayment.Command(ticketId, Amount: 100_000, ReceivedAmount: 120_000, Notes: null),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ChangeAmount.Should().Be(20_000);

        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.ChangeAmount.Should().Be(20_000m);
        ticket.PaidAmount.Should().Be(100_000m);   // 120000 received − 20000 handed back
    }

    [Fact] // refunds count as cash handed back too — ChangeAmount is the merged total
    public async Task Refund_AddsToChangeAmount_AndNeverGoesNegative()
    {
        long ticketId = await SeedOpenTicketAsync(total: 100_000m);

        await BuildHandler().Handle(
            new CreateCashPayment.Command(ticketId, Amount: 100_000, ReceivedAmount: 120_000, Notes: null),
            CancellationToken.None);

        // A discount lowered the total to 60000, so 40000 of what was paid must go back.
        var settled = await _ctx.Tickets.FirstAsync(t => t.Id == ticketId);
        settled.TotalAmount = 60_000m;
        await _ctx.SaveChangesAsync();

        var refund = await BuildHandler().Handle(
            new CreateCashPayment.Command(ticketId, Amount: 0, ReceivedAmount: -40_000, Notes: "Hoàn tiền"),
            CancellationToken.None);

        refund.IsSuccess.Should().BeTrue();
        refund.Value.ChangeAmount.Should().Be(0);   // this transaction handed back no change

        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.ChangeAmount.Should().Be(60_000m);   // 20000 change + 40000 refund, never −40000
        ticket.PaidAmount.Should().Be(60_000m);
        ticket.RefundAmount.Should().Be(0m);        // nothing owed any more

        var lines = await _ctx.TicketPaymentDetails.AsNoTracking()
            .Where(p => p.TicketId == ticketId).Select(p => p.Amount).ToListAsync();
        lines.Should().BeEquivalentTo([120_000m, -20_000m, -40_000m]);

        // The identity the printed bill relies on, valid because the ticket is now settled:
        //   (Σ positive rows) − TotalAmount == ChangeAmount
        decimal gross = lines.Where(a => a > 0).Sum();
        (gross - ticket.TotalAmount).Should().Be(ticket.ChangeAmount);
    }

    [Fact] // assigning per-transaction used to clobber earlier change; derived must accumulate
    public async Task Pay_InTwoInstalments_KeepsChangeFromTheEarlierOne()
    {
        long ticketId = await SeedOpenTicketAsync(total: 100_000m);

        // First instalment hands back 5000 change, second is exact.
        await BuildHandler().Handle(
            new CreateCashPayment.Command(ticketId, Amount: 40_000, ReceivedAmount: 45_000, Notes: null),
            CancellationToken.None);
        await BuildHandler().Handle(
            new CreateCashPayment.Command(ticketId, Amount: 60_000, ReceivedAmount: 60_000, Notes: null),
            CancellationToken.None);

        var ticket = await _ctx.Tickets.AsNoTracking().FirstAsync(t => t.Id == ticketId);
        ticket.ChangeAmount.Should().Be(5_000m);   // used to be 0 — the exact payment overwrote it
        ticket.PaidAmount.Should().Be(100_000m);
    }

    // ==================== Seed ====================

    private async Task<long> SeedOpenTicketAsync(decimal total)
    {
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var area = new Area { Counter = counter, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var table = new Table { Area = area, Code = "B01", SeatCount = 4, Status = TableStatus.Occupied, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var shift = new Shift
        {
            Code = "S_MORNING", Name = "Morning",
            BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now,
        };
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var staff = new StaffAccount
        {
            Username = "cashier1", PasswordHash = "x", FullName = "Cashier One",
            Role = role, IsActive = true, CreatedAt = _now, UpdatedAt = _now,
        };
        var drawer = new CashDrawerSession
        {
            Counter = counter, Shift = shift, OpenedByStaff = staff,
            OpenedAt = _now.AddHours(-1), OpeningCash = 0m,
            Status = CashDrawerStatus.Open, CreatedAt = _now, UpdatedAt = _now,
        };
        _ctx.PaymentMethods.Add(new PaymentMethod
        {
            Code = PaymentMethodCodes.Cash, Name = "Tiền mặt", IsActive = true,
            CreatedAt = _now, UpdatedAt = _now,
        });

        var ticket = new Ticket
        {
            Code = "T-CASH-1", Counter = counter, Area = area, Table = table,
            CashDrawerSession = drawer, Shift = shift,
            Status = TicketStatus.Open, GuestCount = 2,
            Subtotal = total, TotalAmount = total,
            OpenedAt = _now.AddMinutes(-30), CreatedAt = _now, UpdatedAt = _now,
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        _currentStaff = Substitute.For<ICurrentStaff>();
        _currentStaff.StaffAccountId.Returns(staff.Id);

        return ticket.Id;
    }
}
