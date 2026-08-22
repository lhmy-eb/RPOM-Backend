using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Configuration;
using Rpom.Application.Configuration.BatchUpdateConfigValues;
using Rpom.Application.Configuration.UpdateConfigValue;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Configuration;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Configuration;

public sealed class TicketTableModeConfigTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _staffId;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _database.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;

        _context = new ApplicationDbContext(options);
        await _context.Database.MigrateAsync();
        _now = DateTime.UtcNow;

        var role = new Role
        {
            Code = "OWNER",
            Name = "Owner",
            IsSystemRole = true,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var staff = new StaffAccount
        {
            Username = "owner",
            PasswordHash = "hash",
            FullName = "Chủ nhà hàng",
            Role = role,
            IsActive = true,
            IsLocked = false,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.AddRange(role, staff);
        _context.ConfigValues.Add(new ConfigValue
        {
            Code = ConfigCodes.TicketAllowMultipleOpenTicketsPerTable,
            Value = "true",
            ValueType = ConfigValueType.Bool,
            Description = "Ticket table mode",
            Group = ConfigGroup.TicketTable,
            UpdatedAt = _now
        });
        await _context.SaveChangesAsync();
        _staffId = staff.Id;
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Theory]
    [InlineData(null, TicketTableMode.QuickService)]
    [InlineData("garbage", TicketTableMode.QuickService)]
    [InlineData("true", TicketTableMode.QuickService)]
    [InlineData("false", TicketTableMode.Restaurant)]
    public async Task Resolver_UsesDefensiveQuickServiceFallback(
        string? stored,
        TicketTableMode expected)
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(
                ConfigCodes.TicketAllowMultipleOpenTicketsPerTable,
                Arg.Any<CancellationToken>())
            .Returns(stored);

        var service = new TicketTableModeService(config);

        (await service.GetModeAsync(CancellationToken.None)).Should().Be(expected);
    }

    [Fact]
    public async Task QuickServiceToRestaurant_WhenTableIsShared_RejectsBeforeMutation()
    {
        (Ticket first, Ticket second, int tableId, _) = await SeedTwoTicketsAndTwoTablesAsync();
        _context.TicketTableAssignments.AddRange(
            NewAssignment(first.Id, tableId, true),
            NewAssignment(second.Id, tableId, true));
        await _context.SaveChangesAsync();

        var handler = new UpdateConfigValue.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            new TicketTableModeTransitionGuard(_context));
        var result = await handler.Handle(
            new UpdateConfigValue.Command(ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, "false"),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Config.TicketTableModeConflict");
        (await ModeValueAsync()).Should().Be("true");
        (await _context.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task RestaurantToQuickService_WhenTicketOwnsSeveralTables_RejectsWholeBatchBeforeMutation()
    {
        (Ticket ticket, _, int tableA, int tableB) = await SeedTwoTicketsAndTwoTablesAsync();
        _context.TicketTableAssignments.AddRange(
            NewAssignment(ticket.Id, tableA, true),
            NewAssignment(ticket.Id, tableB, false));
        ConfigValue mode = await ModeRowAsync();
        mode.Value = "false";
        _context.ConfigValues.Add(new ConfigValue
        {
            Code = "test.other",
            Value = "before",
            ValueType = ConfigValueType.Text,
            Description = "Atomicity probe",
            Group = ConfigGroup.TicketTable,
            UpdatedAt = _now
        });
        await _context.SaveChangesAsync();

        var handler = new BatchUpdateConfigValues.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            new TicketTableModeTransitionGuard(_context));
        var result = await handler.Handle(
            new BatchUpdateConfigValues.Command(
            [
                new(ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, "true"),
                new("test.other", "after")
            ]),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Config.TicketTableModeConflict");
        (await ModeValueAsync()).Should().Be("false");
        (await _context.ConfigValues.Where(x => x.Code == "test.other").Select(x => x.Value).SingleAsync())
            .Should().Be("before");
        (await _context.AuditLogs.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task SavingSameMode_IsAllowed()
    {
        var handler = new UpdateConfigValue.Handler(
            _context,
            CurrentStaff(),
            Clock(),
            new TicketTableModeTransitionGuard(_context));

        var result = await handler.Handle(
            new UpdateConfigValue.Command(ConfigCodes.TicketAllowMultipleOpenTicketsPerTable, "true"),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await ModeValueAsync()).Should().Be("true");
    }

    private async Task<(Ticket First, Ticket Second, int TableA, int TableB)> SeedTwoTicketsAndTwoTablesAsync()
    {
        var counter = new Counter { Name = "Q1", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var area = new Area { Counter = counter, Name = "Khu A", IsActive = true, CreatedAt = _now, UpdatedAt = _now };
        var tableA = NewTable(area, "A01");
        var tableB = NewTable(area, "A02");
        var shift = new Shift
        {
            Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59),
            IsActive = true, CreatedAt = _now, UpdatedAt = _now
        };
        _context.AddRange(counter, area, tableA, tableB, shift);
        await _context.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = _staffId,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0m,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();

        var first = NewTicket("T-MODE-1", tableA, counter, area, drawer, shift);
        var second = NewTicket("T-MODE-2", tableA, counter, area, drawer, shift);
        _context.Tickets.AddRange(first, second);
        await _context.SaveChangesAsync();
        return (first, second, tableA.Id, tableB.Id);
    }

    private TicketTableAssignment NewAssignment(long ticketId, int tableId, bool isPrimary) => new()
    {
        TicketId = ticketId,
        TableId = tableId,
        IsPrimary = isPrimary,
        AssignedAt = _now
    };

    private Ticket NewTicket(
        string code,
        Table table,
        Counter counter,
        Area area,
        CashDrawerSession drawer,
        Shift shift) => new()
    {
        Code = code,
        TableId = table.Id,
        CounterId = counter.Id,
        AreaId = area.Id,
        CashDrawerSessionId = drawer.Id,
        ShiftId = shift.Id,
        Status = TicketStatus.Open,
        GuestCount = 1,
        OpenedAt = _now,
        CreatedAt = _now,
        UpdatedAt = _now
    };

    private Table NewTable(Area area, string code) => new()
    {
        Area = area,
        Code = code,
        SeatCount = 4,
        Status = TableStatus.Available,
        IsActive = true,
        CreatedAt = _now,
        UpdatedAt = _now
    };

    private async Task<ConfigValue> ModeRowAsync() => await _context.ConfigValues.SingleAsync(x =>
        x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable);

    private async Task<string?> ModeValueAsync() => await _context.ConfigValues
        .AsNoTracking()
        .Where(x => x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable)
        .Select(x => x.Value)
        .SingleAsync();

    private ICurrentStaff CurrentStaff()
    {
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(_staffId);
        return currentStaff;
    }

    private IDateTimeProvider Clock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        return clock;
    }
}
