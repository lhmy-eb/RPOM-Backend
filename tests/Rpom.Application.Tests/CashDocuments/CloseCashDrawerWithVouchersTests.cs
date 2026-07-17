using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.CashDocuments.CreatePayment;
using Rpom.Application.CashDocuments.CreateReceive;
using Rpom.Application.CashDrawers.CloseCashDrawer;
using Rpom.Domain.Access;
using Rpom.Domain.Documents;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.CashDocuments;

public sealed class CloseCashDrawerWithVouchersTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _counterId, _receiveTypeId, _paymentTypeId, _fiftyKDenominationId;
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
    public async Task Close_WithVouchers_ExpectedIncludesReceiveMinusPayment()
    {
        var receiveResult = await new CreateReceive.Handler(_ctx, Staff(), Clock())
            .Handle(new CreateReceive.Command(_counterId, _receiveTypeId, 200_000m, "Chị Lan", "Góp quỹ lẻ"),
                CancellationToken.None);
        receiveResult.IsSuccess.Should().BeTrue();

        var paymentResult = await new CreatePayment.Handler(_ctx, Staff(), Clock())
            .Handle(new CreatePayment.Command(_counterId, _paymentTypeId, 50_000m, "Anh Ba", "Mua đồ dùng"),
                CancellationToken.None);
        paymentResult.IsSuccess.Should().BeTrue();

        var closingCounts = new List<CloseCashDrawer.CashCountInput>
        {
            new(_fiftyKDenominationId, 23) // 23 x 50,000 = 1,150,000
        };

        var result = await new CloseCashDrawer.Handler(_ctx, Staff(), Clock())
            .Handle(new CloseCashDrawer.Command(_drawerSessionId, closingCounts, null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ExpectedClosingCash.Should().Be(1_150_000m);
        result.Value.Variance.Should().Be(0m);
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
        var paymentType = new DocumentType { Code = "PAYMENT_MISC", Name = "Chi khác", Direction = DocumentDirection.Payment, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var fiftyK = new Denomination { FaceValue = 50_000m, Name = "50,000đ", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, counter, shift, receiveType, paymentType, fiftyK);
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
        _paymentTypeId = paymentType.Id;
        _fiftyKDenominationId = fiftyK.Id;
        _drawerSessionId = drawer.Id;
    }
}
