using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

public sealed class TicketTablePersistenceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _context = null!;
    private DateTime _now;
    private int _tableA;
    private int _tableB;
    private int _tableC;
    private int _tableD;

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
    }

    public async Task DisposeAsync()
    {
        await _context.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Model_AllowsSeveralSecondaries_ButOnlyOnePrimaryPerTicket()
    {
        Ticket ticket = await SeedOpenTicketAsync("T-OWNERSHIP-1");

        _context.TicketTableAssignments.AddRange(
            new TicketTableAssignment { TicketId = ticket.Id, TableId = _tableA, IsPrimary = true, AssignedAt = _now },
            new TicketTableAssignment { TicketId = ticket.Id, TableId = _tableB, IsPrimary = false, AssignedAt = _now },
            new TicketTableAssignment { TicketId = ticket.Id, TableId = _tableC, IsPrimary = false, AssignedAt = _now });
        await _context.SaveChangesAsync();

        (await _context.TicketTableAssignments.CountAsync(x => x.TicketId == ticket.Id)).Should().Be(3);

        _context.TicketTableAssignments.Add(
            new TicketTableAssignment { TicketId = ticket.Id, TableId = _tableD, IsPrimary = true, AssignedAt = _now });

        Func<Task> duplicatePrimary = () => _context.SaveChangesAsync();
        await duplicatePrimary.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Model_AllowsQuickServiceTicketsToSharePhysicalTable()
    {
        (Ticket first, Ticket second) = await SeedTwoOpenTicketsAsync();

        _context.TicketTableAssignments.AddRange(
            new TicketTableAssignment { TicketId = first.Id, TableId = _tableA, IsPrimary = true, AssignedAt = _now },
            new TicketTableAssignment { TicketId = second.Id, TableId = _tableA, IsPrimary = true, AssignedAt = _now });
        await _context.SaveChangesAsync();

        (await _context.TicketTableAssignments.CountAsync(x => x.TableId == _tableA)).Should().Be(2);
    }

    [Fact]
    public void InvoiceTableSnapshot_DoesNotReferenceMutableTableEntity()
    {
        var entity = _context.Model.FindEntityType(typeof(TicketInvoiceTable));

        entity.Should().NotBeNull();
        entity!.FindProperty(nameof(TicketInvoiceTable.TableCode))!.GetMaxLength().Should().Be(20);
        entity.GetForeignKeys().Should().ContainSingle(foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(TicketInvoice));
        entity.GetForeignKeys().Should().NotContain(foreignKey =>
            foreignKey.PrincipalEntityType.ClrType == typeof(Table));
    }

    private async Task<(Ticket First, Ticket Second)> SeedTwoOpenTicketsAsync()
    {
        Ticket first = await SeedOpenTicketAsync("T-SHARED-1");
        Ticket second = new()
        {
            Code = "T-SHARED-2",
            CounterId = first.CounterId,
            AreaId = first.AreaId,
            TableId = first.TableId,
            CashDrawerSessionId = first.CashDrawerSessionId,
            ShiftId = first.ShiftId,
            Status = TicketStatus.Open,
            GuestCount = 1,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };

        _context.Tickets.Add(second);
        await _context.SaveChangesAsync();
        return (first, second);
    }

    private async Task<Ticket> SeedOpenTicketAsync(string ticketCode)
    {
        var counter = new Counter
        {
            Name = "Q1",
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var area = new Area
        {
            Name = "Khu A",
            Counter = counter,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var tables = new[]
        {
            NewTable(area, "A01"),
            NewTable(area, "A02"),
            NewTable(area, "A03"),
            NewTable(area, "A04")
        };
        var shift = new Shift
        {
            Code = "S1",
            Name = "Sáng",
            BeginTime = new TimeOnly(0, 0),
            EndTime = new TimeOnly(23, 59),
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var role = new Role
        {
            Code = "CASHIER",
            Name = "Cashier",
            IsSystemRole = true,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        var staff = new StaffAccount
        {
            Username = "cashier",
            PasswordHash = "hash",
            FullName = "Thu ngân",
            Role = role,
            IsActive = true,
            IsLocked = false,
            CreatedAt = _now,
            UpdatedAt = _now
        };

        _context.AddRange(counter, area, shift, role, staff);
        _context.AddRange(tables);
        await _context.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open,
            OpeningCash = 0m,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.CashDrawerSessions.Add(drawer);
        await _context.SaveChangesAsync();

        var ticket = new Ticket
        {
            Code = ticketCode,
            CounterId = counter.Id,
            AreaId = area.Id,
            TableId = tables[0].Id,
            CashDrawerSessionId = drawer.Id,
            ShiftId = shift.Id,
            Status = TicketStatus.Open,
            GuestCount = 2,
            OpenedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now
        };
        _context.Tickets.Add(ticket);
        await _context.SaveChangesAsync();

        _tableA = tables[0].Id;
        _tableB = tables[1].Id;
        _tableC = tables[2].Id;
        _tableD = tables[3].Id;
        return ticket;
    }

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
}
