using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Configuration;
using Rpom.Application.EInvoicing.ProcessPendingEInvoices;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class ProcessPendingEInvoicesTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private static readonly DateTime Now = new(2026, 7, 12, 10, 0, 0, DateTimeKind.Utc);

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
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Processes_due_pending_and_retryable_failed_but_skips_not_due_and_not_retryable()
    {
        long ticketA = await SeedTicketWithInvoiceAsync("T-A", EInvoiceStatus.Pending,
            scheduledPublishAt: Now.AddMinutes(-1));
        long ticketB = await SeedTicketWithInvoiceAsync("T-B", EInvoiceStatus.Pending,
            scheduledPublishAt: Now.AddMinutes(10));
        long ticketC = await SeedTicketWithInvoiceAsync("T-C", EInvoiceStatus.Failed,
            retryCount: 1);

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceAutoPublishEnabled, Arg.Any<CancellationToken>()).Returns("true");
        config.GetAsync(ConfigCodes.EInvoiceMaxRetry, Arg.Any<CancellationToken>()).Returns("5");

        var publisher = Substitute.For<IEInvoicePublishService>();
        publisher.PublishAsync(Arg.Any<long>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        var handler = new ProcessPendingEInvoices.Handler(_ctx, publisher, clock, config);
        var result = await handler.Handle(new ProcessPendingEInvoices.Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Processed.Should().Be(2);

        await publisher.Received(1).PublishAsync(ticketA, Arg.Any<CancellationToken>());
        await publisher.Received(1).PublishAsync(ticketC, Arg.Any<CancellationToken>());
        await publisher.DidNotReceive().PublishAsync(ticketB, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task One_ticket_throwing_does_not_abort_the_rest_of_the_batch()
    {
        long ticketA = await SeedTicketWithInvoiceAsync("T-E", EInvoiceStatus.Pending,
            scheduledPublishAt: Now.AddMinutes(-2));
        long ticketB = await SeedTicketWithInvoiceAsync("T-F", EInvoiceStatus.Pending,
            scheduledPublishAt: Now.AddMinutes(-1));

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceAutoPublishEnabled, Arg.Any<CancellationToken>()).Returns("true");
        config.GetAsync(ConfigCodes.EInvoiceMaxRetry, Arg.Any<CancellationToken>()).Returns("5");

        var publisher = Substitute.For<IEInvoicePublishService>();
        publisher.PublishAsync(ticketA, Arg.Any<CancellationToken>())
            .Returns<Task<Result>>(_ => throw new InvalidOperationException("boom"));
        publisher.PublishAsync(ticketB, Arg.Any<CancellationToken>()).Returns(Result.Success());

        var handler = new ProcessPendingEInvoices.Handler(_ctx, publisher, clock, config);
        var result = await handler.Handle(new ProcessPendingEInvoices.Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await publisher.Received(1).PublishAsync(ticketB, Arg.Any<CancellationToken>());
        result.Value.Failed.Should().Be(1);
    }

    [Fact]
    public async Task Data_integrity_failure_is_counted_and_not_retried_by_later_ticks()
    {
        long ticketId = await SeedTicketWithInvoiceAsync(
            "T-BAD-DATA", EInvoiceStatus.Pending, scheduledPublishAt: Now.AddMinutes(-1));

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceAutoPublishEnabled, Arg.Any<CancellationToken>()).Returns("true");
        config.GetAsync(ConfigCodes.EInvoiceMaxRetry, Arg.Any<CancellationToken>()).Returns("5");
        var publisher = Substitute.For<IEInvoicePublishService>();
        publisher.PublishAsync(ticketId, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(BillingDocumentErrors.DataIntegrity));

        var handler = new ProcessPendingEInvoices.Handler(_ctx, publisher, clock, config);
        var result = await handler.Handle(new ProcessPendingEInvoices.Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Processed.Should().Be(0);
        result.Value.Failed.Should().Be(1);

        _ctx.ChangeTracker.Clear();
        EInvoice einvoice = await _ctx.EInvoices.SingleAsync(x => x.TicketId == ticketId);
        einvoice.Status.Should().Be(EInvoiceStatus.Failed);
        einvoice.RetryCount.Should().Be(5);
        einvoice.LastError.Should().Contain("BillingDocument.DataIntegrity");

        config.GetAsync(ConfigCodes.EInvoiceMaxRetry, Arg.Any<CancellationToken>()).Returns("10");
        var laterTick = await handler.Handle(
            new ProcessPendingEInvoices.Command(), CancellationToken.None);

        laterTick.Value.Processed.Should().Be(0);
        laterTick.Value.Failed.Should().Be(0);
        await publisher.Received(1).PublishAsync(ticketId, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Skips_everything_when_einvoice_disabled()
    {
        await SeedTicketWithInvoiceAsync("T-D", EInvoiceStatus.Pending,
            scheduledPublishAt: Now.AddMinutes(-1));

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceAutoPublishEnabled, Arg.Any<CancellationToken>()).Returns("false");

        var publisher = Substitute.For<IEInvoicePublishService>();

        var handler = new ProcessPendingEInvoices.Handler(_ctx, publisher, clock, config);
        var result = await handler.Handle(new ProcessPendingEInvoices.Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Processed.Should().Be(0);

        await publisher.DidNotReceiveWithAnyArgs().PublishAsync(default, default);
    }

    // ==================== Seed helpers ====================

    private async Task<long> SeedTicketWithInvoiceAsync(
        string ticketCode,
        string status,
        DateTime? scheduledPublishAt = null,
        int retryCount = 0)
    {
        var counter = new Counter { Name = "Q1-" + ticketCode, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Counters.Add(counter);
        await _ctx.SaveChangesAsync();

        var area = new Area { CounterId = counter.Id, Name = "Khu A", IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Areas.Add(area);
        await _ctx.SaveChangesAsync();

        var table = new Table { AreaId = area.Id, Code = "B01-" + ticketCode, SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Tables.Add(table);
        await _ctx.SaveChangesAsync();

        var shift = new Shift { Code = "S_" + ticketCode, Name = "Morning", BeginTime = new TimeOnly(7, 0), EndTime = new TimeOnly(15, 0), IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();

        var role = new Role { Code = "OWNER_" + ticketCode, Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.Roles.Add(role);
        await _ctx.SaveChangesAsync();

        var staff = new StaffAccount { Username = "o_" + ticketCode, PasswordHash = "x", FullName = "Owner", RoleId = role.Id, IsActive = true, IsLocked = false, CreatedAt = Now, UpdatedAt = Now };
        _ctx.StaffAccounts.Add(staff);
        await _ctx.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id, OpenedAt = Now.AddHours(-2),
            OpeningCash = 1_000_000, Status = CashDrawerStatus.Open,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = ticketCode, CounterId = counter.Id, AreaId = area.Id, TableId = table.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Status = TicketStatus.Closed, GuestCount = 2,
            Subtotal = 100, TotalAmount = 100,
            OpenedAt = Now.AddHours(-1), ClosedAt = Now,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var einv = new EInvoice
        {
            TicketId = ticket.Id, CustomerName = "Khách lẻ",
            Status = status, BuyerType = EInvoiceBuyerType.Individual,
            ScheduledPublishAt = scheduledPublishAt,
            RetryCount = retryCount,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.EInvoices.Add(einv);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }
}
