using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Ai.SalesOperations.GetTicketOperations;
using Rpom.Application.Reports;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

public sealed class SalesOperationsQueryTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private readonly DateTime _day = new(2026, 8, 20, 12, 0, 0, DateTimeKind.Utc);
    private ApplicationDbContext _ctx = null!;
    private Counter _counter = null!;
    private Area _area = null!;
    private Table _table = null!;
    private Shift _shift = null!;
    private CashDrawerSession _drawer = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(), x => x.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention().Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        await SeedReferenceDataAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Ticket_UsesTerminalTimestampBeforeOpenedTimestamp_AndLimitsOnlyDetailRows()
    {
        await SeedTicketAsync("TK-OPEN", TicketStatus.Open, openedAt: _day.AddHours(-1));
        await SeedTicketAsync("TK-CLOSED", TicketStatus.Closed, openedAt: _day.AddHours(-4), closedAt: _day.AddHours(2));
        await SeedTicketAsync("TK-CANCELLED", TicketStatus.Cancelled, openedAt: _day.AddHours(-3), cancelledAt: _day.AddHours(1));

        var result = await new GetTicketOperations.Handler(_ctx).Handle(
            new GetTicketOperations.Query(Filter(), Limit: 2), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var response = result.Value;
        response.Summary.DateBasis.Should().Be("closedAt|cancelledAt|openedAt");
        response.Summary.TotalTickets.Should().Be(3);
        response.Summary.OpenTickets.Should().Be(1);
        response.Summary.ClosedTickets.Should().Be(1);
        response.Summary.CancelledTickets.Should().Be(1);
        response.Rows.Select(x => x.TicketCode).Should().Equal("TK-CLOSED", "TK-CANCELLED");
        response.Rows.Select(x => x.EventAt).Should().Equal(_day.AddHours(2), _day.AddHours(1));
        response.Breakdowns.ByStatus.Select(x => new { x.Status, x.TicketCount }).Should().Equal(
            new { Status = TicketStatus.Cancelled, TicketCount = 1 },
            new { Status = TicketStatus.Closed, TicketCount = 1 },
            new { Status = TicketStatus.Open, TicketCount = 1 });
        response.Breakdowns.ByDay.Should().ContainSingle(x => x.TicketCount == 3);
        response.TotalCount.Should().Be(3);
        response.ReturnedCount.Should().Be(2);
        response.IsTruncated.Should().BeTrue();
    }

    [Theory]
    [InlineData("UNKNOWN", 25)]
    [InlineData(null, 0)]
    [InlineData(null, 201)]
    public async Task Ticket_ReturnsStableValidationFailure_ForInvalidStatusOrLimit(string? status, int limit)
    {
        var result = await new GetTicketOperations.Handler(_ctx).Handle(
            new GetTicketOperations.Query(Filter(), Status: status, Limit: limit), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("SalesOperations.InvalidArguments");
        result.Error.Type.Should().Be(Rpom.Domain.Common.ErrorType.Validation);
    }

    [Fact]
    public void Ticket_Row_CannotExposeBuyerOrSecretFields()
    {
        string[] forbidden = ["Buyer", "Tax", "Cccd", "Phone", "Email", "Password", "Secret", "ApiKey", "GuestQrToken"];

        typeof(GetTicketOperations.Row).GetProperties().Select(x => x.Name)
            .Should().NotContain(name => forbidden.Any(fragment => name.Contains(fragment, StringComparison.OrdinalIgnoreCase)));
    }

    private ReportFilter Filter() => new(_day.Date, _day.Date, null, null, null, null);

    private async Task SeedReferenceDataAsync()
    {
        var role = new Role { Id = 1, Code = "TEST", Name = "Test", IsSystemRole = true, CreatedAt = _day, UpdatedAt = _day };
        _counter = new Counter { Id = 1, Name = "Main", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _area = new Area { Id = 1, CounterId = 1, Name = "Main area", IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _table = new Table { Id = 1, AreaId = 1, Code = "T1", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _shift = new Shift { Id = 1, Code = "DAY", Name = "Day", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 0), IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        var staff = new StaffAccount { Id = 1, Username = "opener", FullName = "Opener", PasswordHash = "hash", RoleId = 1, IsActive = true, CreatedAt = _day, UpdatedAt = _day };
        _drawer = new CashDrawerSession { Id = 1, CounterId = 1, ShiftId = 1, OpenedByStaffAccountId = 1, OpenedAt = _day.AddHours(-1), OpeningCash = 0, Status = CashDrawerStatus.Open, CreatedAt = _day, UpdatedAt = _day };
        _ctx.AddRange(role, _counter, _area, _table, _shift, staff, _drawer);
        await _ctx.SaveChangesAsync();
    }

    private async Task SeedTicketAsync(string code, string status, DateTime openedAt, DateTime? closedAt = null, DateTime? cancelledAt = null)
    {
        _ctx.Tickets.Add(new Ticket
        {
            Code = code,
            CounterId = _counter.Id,
            AreaId = _area.Id,
            TableId = _table.Id,
            CashDrawerSessionId = _drawer.Id,
            ShiftId = _shift.Id,
            Status = status,
            GuestCount = 2,
            OpenedAt = openedAt,
            ClosedAt = closedAt,
            CancelledAt = cancelledAt,
            Subtotal = 100m,
            TotalAmount = 100m,
            PaidAmount = 100m,
            CreatedAt = openedAt,
            UpdatedAt = openedAt,
        });
        await _ctx.SaveChangesAsync();
    }
}
