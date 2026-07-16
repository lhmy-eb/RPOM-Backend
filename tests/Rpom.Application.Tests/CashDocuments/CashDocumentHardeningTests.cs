using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.CashDocuments.CreateReceive;
using Rpom.Domain.Access;
using Rpom.Domain.Documents;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.CashDocuments;

/// <summary>
///     Task 15 hardening — proves the voucher-code unique-violation race is caught and mapped
///     to <see cref="CashDocumentErrors.CodeConflict" /> instead of surfacing as an unhandled
///     DbUpdateException (500).
/// </summary>
public sealed class CashDocumentHardeningTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _counterId, _receiveTypeId;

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

    [Fact]
    public async Task CreateReceive_CodeAlreadyTaken_ReturnsCodeConflict_NotException()
    {
        // Pre-insert a Document with a fixed Code, then let CashDocumentFactory.NextCodeAsync
        // (count-then-format) compute the SAME code for the real create below: since it counts
        // existing (Direction, Date) rows to derive the sequence number, one pre-existing row
        // makes the next computed code "PT-20260712-002" — exactly what we pre-insert here. This
        // simulates the outcome of a concurrent create winning the race — the unique index on
        // documents.code is what actually protects correctness; here we assert the resulting
        // DbUpdateException is handled gracefully rather than crashing the request.
        var now = DateTime.UtcNow;
        _ctx.Documents.Add(new Document
        {
            Code = "PT-20260712-002",
            DocumentTypeId = _receiveTypeId,
            Direction = DocumentDirection.Receive,
            DocumentDate = new DateOnly(2026, 7, 12),
            Status = DocumentStatus.Active,
            CreatedAt = now,
            UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        var act = async () => await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _receiveTypeId, 200_000m, "Chị Lan", "Góp quỹ lẻ"),
                CancellationToken.None);

        var result = await act();

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(CashDocumentErrors.CodeConflict);
    }

    // ---- helpers ----

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(new DateTime(2026, 7, 12, 8, 0, 0, DateTimeKind.Utc));
        return c;
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngân", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S1", Name = "Sáng", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        var receiveType = new DocumentType { Code = "RECEIVE_MISC", Name = "Thu khác", Direction = DocumentDirection.Receive, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, counter, shift, receiveType);
        await _ctx.SaveChangesAsync();

        var drawer = new CashDrawerSession
        {
            CounterId = counter.Id,
            ShiftId = shift.Id,
            OpenedByStaffAccountId = staff.Id,
            Status = CashDrawerStatus.Open,
            OpeningCash = 1_000_000m,
            OpenedAt = now,
            CreatedAt = now,
            UpdatedAt = now
        };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id;
        _counterId = counter.Id;
        _receiveTypeId = receiveType.Id;
    }
}
