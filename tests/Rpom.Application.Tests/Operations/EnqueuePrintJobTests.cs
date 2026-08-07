using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Printing.EnqueuePrintJob;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Domain.Access;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Operations;

public sealed class EnqueuePrintJobTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _counterId;
    private long _ticketId;
    private static readonly DateTime Now = new(2026, 6, 30, 10, 0, 0, DateTimeKind.Utc);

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

        // Seed FK graph: Counter -> Area -> Table, Shift, Role+StaffAccount -> CashDrawerSession -> Ticket.
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngan", Role = role, IsActive = true, IsLocked = false, CreatedAt = Now, UpdatedAt = Now };
        var counter = new Counter { Name = "Counter 1", DisplayOrder = 1, IsActive = true,
            CreatedAt = Now, UpdatedAt = Now };
        var area = new Area { Counter = counter, Name = "Floor 1", DisplayOrder = 1, IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = Now, UpdatedAt = Now };
        var table = new Table { Area = area, Code = "B01", SeatCount = 4, Status = TableStatus.Available,
            IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var shift = new Shift { Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0),
            EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        _ctx.AddRange(counter, area, table, shift, role, staff);
        await _ctx.SaveChangesAsync();
        _counterId = counter.Id;

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = Now,
            CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.Add(drawer);
        await _ctx.SaveChangesAsync();

        var ticket = new Ticket
        {
            TableId = table.Id, AreaId = area.Id, CounterId = counter.Id,
            CashDrawerSessionId = drawer.Id, ShiftId = shift.Id,
            Code = "TK-001", GuestCount = 2, Status = TicketStatus.Open,
            OpenedAt = Now, CreatedAt = Now, UpdatedAt = Now
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();
        _ticketId = ticket.Id;

        // Seed PrintConfig for TAM_TINH at this counter.
        _ctx.PrintConfigs.Add(new PrintConfig
        {
            CounterId = _counterId, PrintType = PrintType.TamTinh,
            PrinterName = "EPSON_A", UpdatedAt = Now
        });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(Now);
        return c;
    }

    [Fact]
    public async Task TamTinh_resolves_printer_from_ticket_counter_and_enqueues_pending()
    {
        var handler = new EnqueuePrintJob.Handler(_ctx, Clock());
        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.TamTinh, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var job = await _ctx.PrintJobs.SingleAsync();
        job.PrinterName.Should().Be("EPSON_A");
        job.CounterId.Should().Be(_counterId);
        job.Status.Should().Be(PrintJobStatus.Pending);
        job.PrintType.Should().Be(PrintType.TamTinh);
        job.EntityType.Should().Be(PrintEntityType.Ticket);
        job.EntityId.Should().Be(_ticketId);
    }

    [Fact]
    public async Task Missing_config_returns_ConfigMissing()
    {
        var handler = new EnqueuePrintJob.Handler(_ctx, Clock());
        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(PrintJobErrors.ConfigMissing);
    }

    [Fact]
    public async Task Unknown_ticket_returns_EntityNotFound()
    {
        var handler = new EnqueuePrintJob.Handler(_ctx, Clock());
        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.TamTinh, PrintEntityType.Ticket, 999999),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(PrintJobErrors.EntityNotFound);
    }

    [Fact]
    public async Task Enqueues_KiemMon_job_for_the_tickets_counter()
    {
        _ctx.PrintConfigs.Add(new PrintConfig
        {
            CounterId = _counterId,
            PrintType = PrintType.KiemMon,
            PrinterName = "EPSON_CHECK",
            UpdatedAt = Now
        });
        await _ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var handler = new EnqueuePrintJob.Handler(_ctx, clock);

        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.KiemMon, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        PrintJob job = await _ctx.PrintJobs.SingleAsync(j => j.PrintType == PrintType.KiemMon);
        job.CounterId.Should().Be(_counterId);
        job.KitchenStationId.Should().BeNull();
        job.PrinterName.Should().Be("EPSON_CHECK");
        job.Status.Should().Be(PrintJobStatus.Pending);
        job.EntityId.Should().Be(_ticketId);
    }

    /// <summary>
    ///     Reprint: a CLOSED ticket must still enqueue. The handler is deliberately
    ///     status-blind — closing is a separate call, so nothing here may reject a
    ///     ticket for already being closed.
    /// </summary>
    [Fact]
    public async Task Enqueues_KetThuc_for_an_already_closed_ticket()
    {
        Ticket ticket = await _ctx.Tickets.SingleAsync(t => t.Id == _ticketId);
        ticket.Status = TicketStatus.Closed;

        _ctx.PrintConfigs.Add(new PrintConfig
        {
            CounterId = _counterId,
            PrintType = PrintType.KetThuc,
            PrinterName = "EPSON_BILL",
            UpdatedAt = Now
        });
        await _ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var handler = new EnqueuePrintJob.Handler(_ctx, clock);

        var result = await handler.Handle(
            new EnqueuePrintJob.Command(PrintType.KetThuc, PrintEntityType.Ticket, _ticketId),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        PrintJob job = await _ctx.PrintJobs.SingleAsync(j => j.PrintType == PrintType.KetThuc);
        job.PrinterName.Should().Be("EPSON_BILL");
        job.CounterId.Should().Be(_counterId);
        job.Status.Should().Be(PrintJobStatus.Pending);
        job.EntityId.Should().Be(_ticketId);
    }
}
