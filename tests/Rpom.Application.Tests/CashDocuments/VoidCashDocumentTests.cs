using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.CashDocuments.CreateReceive;
using Rpom.Application.CashDocuments.VoidCashDocument;
using Rpom.Domain.Access;
using Rpom.Domain.Documents;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.CashDocuments;

public sealed class VoidCashDocumentTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _counterId, _receiveTypeId;
    private long _drawerSessionId;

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
    public async Task Void_ActiveVoucher_OpenSession_SetsVoided()
    {
        long documentId = await CreateReceiveAsync();

        var result = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(documentId, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var document = await _ctx.Documents.FirstAsync(d => d.Id == documentId);
        document.Status.Should().Be(DocumentStatus.Voided);
    }

    [Fact]
    public async Task Void_ClosedSession_Fails()
    {
        long documentId = await CreateReceiveAsync();

        var drawer = await _ctx.CashDrawerSessions.FirstAsync(d => d.Id == _drawerSessionId);
        drawer.Status = CashDrawerStatus.Closed;
        await _ctx.SaveChangesAsync();

        var result = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(documentId, null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(CashDocumentErrors.SessionClosed);
    }

    [Fact]
    public async Task Void_AlreadyVoided_Fails()
    {
        long documentId = await CreateReceiveAsync();

        var first = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(documentId, null), CancellationToken.None);
        first.IsSuccess.Should().BeTrue();

        var second = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(documentId, null), CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Should().Be(CashDocumentErrors.AlreadyVoided);
    }

    [Fact]
    public async Task Void_NotFound_Fails()
    {
        var result = await new VoidCashDocument.Handler(_ctx, Staff(), Clock())
            .Handle(new VoidCashDocument.Command(999_999L, null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(CashDocumentErrors.NotFound);
    }

    // ---- helpers ----

    private async Task<long> CreateReceiveAsync()
    {
        var result = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _receiveTypeId, 100_000m, null, null),
                CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        return result.Value.DocumentId;
    }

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
        _drawerSessionId = drawer.Id;
    }
}
