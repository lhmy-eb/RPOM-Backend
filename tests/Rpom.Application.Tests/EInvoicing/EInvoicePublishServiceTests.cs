using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Configuration;
using Rpom.Application.Abstraction.Behaviors;
using Rpom.Application.EInvoicing.PublishEInvoice;
using Rpom.Application.EInvoicing.PublishEInvoiceNow;
using Rpom.Domain.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.EInvoicing;

public sealed class EInvoicePublishServiceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private DateTime _now;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(_options);
        await _ctx.Database.MigrateAsync();
        _now = DateTime.UtcNow;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Successful_publish_updates_einvoice_and_returns_success()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-PUB-1");

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(true, EInvoiceStatus.Published, "M1-25-ABC", "SBM1", "guid-1", 10, null, null));

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        var result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var einv = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Published);
        einv.Mcqt.Should().Be("M1-25-ABC");
        einv.InvoiceNumber.Should().Be(10);
        einv.PublishedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task AllocatedAggregateServiceChargeVatIsSentToGatewayOnce()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-PUB-SC");
        TicketInvoice snapshot = await _ctx.TicketInvoices
            .Include(x => x.Lines)
            .SingleAsync(x => x.TicketId == ticketId);
        snapshot.Subtotal = 160_200m;
        snapshot.ServiceChargeAmount = 8_010m;
        snapshot.ServiceChargeVatPercent = 8m;
        snapshot.VatAmount = 641m;
        snapshot.TotalAmount = 168_851m;

        TicketInvoiceLine first = snapshot.Lines.Single();
        first.ItemCode = "A";
        first.ItemName = "Món A";
        first.UnitPrice = 80_100m;
        first.LineSubtotal = 80_100m;
        first.ServiceChargeAmount = 4_005m;
        first.ServiceChargeVatPercent = 8m;
        first.VatScAmount = 320m;
        first.VatAmount = 320m;
        first.TotalAmount = 84_425m;
        snapshot.Lines.Add(new TicketInvoiceLine
        {
            ItemId = 2,
            ItemCode = "B",
            ItemName = "Món B",
            UomCode = "PHAN",
            UomName = "Phần",
            Quantity = 1m,
            UnitPrice = 80_100m,
            LineSubtotal = 80_100m,
            ServiceChargeAmount = 4_005m,
            ServiceChargeVatPercent = 8m,
            VatScAmount = 321m,
            VatAmount = 321m,
            TotalAmount = 84_426m,
            DisplayOrder = 2,
            CreatedAt = _now
        });
        await _ctx.SaveChangesAsync();

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(
                true, EInvoiceStatus.Published, "M1-25-SC", "SBMSC", "guid-sc", 11, null, null));
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        Result result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await gateway.Received(1).PublishAsync(
            Arg.Is<EInvoicePublishRequest>(request =>
                request.TotalAmount == 168_851m &&
                request.Lines.Single(x => x.ItemCode == "SERVICE_CHARGE").VatAmount == 641m),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failed_publish_marks_failed_and_increments_retry()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-PUB-2");

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(false, EInvoiceStatus.Failed, null, null, null, null, "296", "Ngày HĐ không hợp lệ"));

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        var result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsFailure.Should().BeTrue();

        var einv = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Failed);
        einv.RetryCount.Should().Be(1);
        einv.LastError.Should().Contain("296");
    }

    [Fact]
    public async Task Fresh_publishing_row_is_skipped_and_gateway_is_never_called()
    {
        long ticketId = await SeedTicketWithInvoiceAsync(
            "T-PUB-3", status: EInvoiceStatus.Publishing, updatedAt: _now);

        var gateway = Substitute.For<IEInvoiceGateway>();
        var config = Substitute.For<IConfigValueService>();
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        var result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await gateway.DidNotReceiveWithAnyArgs().PublishAsync(default!, default);
    }

    [Fact]
    public async Task Stuck_publishing_row_older_than_threshold_is_retried_via_gateway()
    {
        long ticketId = await SeedTicketWithInvoiceAsync(
            "T-PUB-4", status: EInvoiceStatus.Publishing, updatedAt: _now.AddMinutes(-5));

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(true, EInvoiceStatus.Published, "M1-25-ABC", "SBM1", "guid-1", 10, null, null));

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        var result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        await gateway.Received(1).PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Failed_publish_keeps_previously_stored_van_ids_and_persists_any_new_ones()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-PUB-5");

        var gateway = Substitute.For<IEInvoiceGateway>();
        // MInvoice can return a lookup code even when the overall call is not Ok.
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(false, EInvoiceStatus.Failed, null, "SBM-PARTIAL", null, null, "296", "Ngày HĐ không hợp lệ"));

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        var result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsFailure.Should().BeTrue();

        var einv = await _ctx.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Failed);
        einv.LookupCode.Should().Be("SBM-PARTIAL");
    }

    [Fact]
    public async Task Invalid_document_is_rejected_before_status_change_and_gateway_call()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-PUB-BAD");
        TicketInvoiceLine line = await _ctx.TicketInvoiceLines.SingleAsync();
        line.VatItemAmount = 1m;
        await _ctx.SaveChangesAsync();

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(
                true, EInvoiceStatus.Published, "M1", "SBM1", "guid-1", 1, null, null));
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var service = new EInvoicePublishService(_ctx, gateway, config, clock);
        Result result = await service.PublishAsync(ticketId, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(BillingDocumentErrors.DataIntegrity);
        await gateway.DidNotReceiveWithAnyArgs().PublishAsync(default!, default);

        EInvoice einv = await _ctx.EInvoices.AsNoTracking().SingleAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Pending);
    }

    // ==================== Seed helpers ====================

    /// <summary>
    ///     Hồi quy: PublishEInvoiceNow trả Result thất bại khi MInvoice từ chối, và
    ///     TransactionPipelineBehavior rollback mọi Result thất bại. Nếu lệnh không được miễn trừ
    ///     (ICommitOnFailure) thì RetryCount, LastError và định danh VAN MInvoice đã cấp sẽ bị xoá
    ///     — dẫn tới retry vô hạn và nguy cơ phát hành trùng số hoá đơn.
    ///     Các test khác trong lớp này gọi thẳng service nên không đi qua pipeline và không bắt được lỗi đó.
    /// </summary>
    [Fact]
    public async Task PublishNow_ThroughTransactionPipeline_KeepsFailureStateAndVanIdentifiers()
    {
        long ticketId = await SeedTicketWithInvoiceAsync("T-PUB-PIPE");

        var gateway = Substitute.For<IEInvoiceGateway>();
        gateway.PublishAsync(Arg.Any<EInvoicePublishRequest>(), Arg.Any<CancellationToken>())
            .Returns(new EInvoicePublishResult(
                false, EInvoiceStatus.Failed, "M1-25-XYZ", "SBM9", "guid-9", 42, "296", "Ngày HĐ không hợp lệ"));

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.EInvoiceSeries, Arg.Any<CancellationToken>()).Returns("1C25MYY");
        config.GetAsync(ConfigCodes.EInvoicePaymentMethodName, Arg.Any<CancellationToken>()).Returns("TM/CK");

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);

        var handler = new PublishEInvoiceNow.Handler(
            _ctx, new EInvoicePublishService(_ctx, gateway, config, clock), clock);
        var behavior =
            new TransactionPipelineBehavior<PublishEInvoiceNow.Command, Result<PublishEInvoiceNow.Response>>(_ctx);

        Result<PublishEInvoiceNow.Response> response = await behavior.Handle(
            new PublishEInvoiceNow.Command(ticketId),
            () => handler.Handle(new PublishEInvoiceNow.Command(ticketId), CancellationToken.None),
            CancellationToken.None);

        response.IsFailure.Should().BeTrue();

        await using var verification = new ApplicationDbContext(_options);
        EInvoice einv = await verification.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == ticketId);
        einv.Status.Should().Be(EInvoiceStatus.Failed);
        einv.RetryCount.Should().Be(1);
        einv.LastError.Should().Contain("296");
        einv.Mcqt.Should().Be("M1-25-XYZ");
        einv.LookupCode.Should().Be("SBM9");
        einv.InvoiceGuid.Should().Be("guid-9");
        einv.InvoiceNumber.Should().Be(42);
    }

    private async Task<long> SeedTicketWithInvoiceAsync(
        string ticketCode, string status = EInvoiceStatus.Pending, DateTime? updatedAt = null)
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
                    ItemId = 1, ItemCode = "HH001", ItemName = "Phở", UomCode = "PHAN", UomName = "Phần",
                    Quantity = 1, UnitPrice = 100, LineSubtotal = 100, TotalAmount = 100,
                    DisplayOrder = 1, CreatedAt = _now
                }
            }
        };
        _ctx.TicketInvoices.Add(snap);
        await _ctx.SaveChangesAsync();

        var einv = new EInvoice
        {
            TicketId = ticket.Id, CustomerName = "Khách lẻ",
            Status = status, BuyerType = EInvoiceBuyerType.Individual,
            CreatedAt = _now, UpdatedAt = updatedAt ?? _now
        };
        _ctx.EInvoices.Add(einv);
        await _ctx.SaveChangesAsync();

        return ticket.Id;
    }
}
