using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Areas.GetAreaServiceCharges;
using Rpom.Application.Areas.UpdateAreaServiceCharge;
using Rpom.Domain.Access;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Areas;

/// <summary>
/// Integration coverage for the dedicated service-charge-per-area slices (read list + update)
/// against a real Postgres container.
/// </summary>
public sealed class AreaServiceChargeTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private int _staffId;
    private int _vipAreaId;
    private int _mainAreaId;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _db.GetConnectionString(),
                npgsqlOptions => npgsqlOptions
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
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

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var counter = new Counter { Name = "Tầng 1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var vip = new Area
        {
            Counter = counter, Name = "Khu VIP", DisplayOrder = 2, IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now,
        };
        var main = new Area
        {
            Counter = counter, Name = "Khu thường", DisplayOrder = 1, IsActive = true,
            ServiceChargePercent = 0m, ServiceChargeVatPercent = 0m, CreatedAt = now, UpdatedAt = now,
        };
        var role = new Role { Code = "OWNER", Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount
        {
            Username = "owner", PasswordHash = "x", FullName = "Owner",
            Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now,
        };
        _ctx.AddRange(counter, vip, main, role, staff);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id;
        _vipAreaId = vip.Id;
        _mainAreaId = main.Id;
    }

    private UpdateAreaServiceCharge.Handler UpdateHandler()
    {
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(_staffId);
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(DateTime.UtcNow);
        return new UpdateAreaServiceCharge.Handler(_ctx, staff, clock, Substitute.For<IVersionService>());
    }

    [Fact]
    public async Task GetAreaServiceCharges_ReturnsAllAreasWithCounterAndSc_OrderedByDisplayOrder()
    {
        var result = await new GetAreaServiceCharges.Handler(_ctx)
            .Handle(new GetAreaServiceCharges.Query(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var rows = result.Value;
        rows.Should().HaveCount(2);

        // Ordered by counter, then displayOrder → "Khu thường" (1) before "Khu VIP" (2).
        rows[0].AreaName.Should().Be("Khu thường");
        rows[0].CounterName.Should().Be("Tầng 1");
        rows[1].AreaName.Should().Be("Khu VIP");
        rows[1].ServiceChargePercent.Should().Be(5m);
        rows[1].ServiceChargeVatPercent.Should().Be(8m);
    }

    [Fact]
    public async Task UpdateAreaServiceCharge_PersistsBothPercentsAndWritesAudit()
    {
        var result = await UpdateHandler()
            .Handle(new UpdateAreaServiceCharge.Command(_mainAreaId, 10m, 8m), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ServiceChargePercent.Should().Be(10m);

        var area = await _ctx.Areas.AsNoTracking().FirstAsync(a => a.Id == _mainAreaId);
        area.ServiceChargePercent.Should().Be(10m);
        area.ServiceChargeVatPercent.Should().Be(8m);

        var audit = await _ctx.AuditLogs.AsNoTracking()
            .FirstAsync(a => a.EntityType == nameof(Area) && a.EntityId == _mainAreaId
                             && a.Action == "UPDATE_SERVICE_CHARGE");
        audit.Summary.Should().Contain("serviceChargePercent");
    }

    [Fact]
    public async Task UpdateAreaServiceCharge_UnknownArea_ReturnsNotFound()
    {
        var result = await UpdateHandler()
            .Handle(new UpdateAreaServiceCharge.Command(999999, 5m, 8m), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Area.NotFound");
    }

    [Theory]
    [InlineData(-1, 8)]
    [InlineData(101, 8)]
    [InlineData(5, -1)]
    [InlineData(5, 101)]
    public void Validator_RejectsPercentsOutOf0To100(decimal scPercent, decimal scVatPercent)
        => new UpdateAreaServiceCharge.Validator()
            .Validate(new UpdateAreaServiceCharge.Command(1, scPercent, scVatPercent))
            .IsValid.Should().BeFalse();

    [Fact]
    public void Validator_AcceptsBoundaryPercents()
        => new UpdateAreaServiceCharge.Validator()
            .Validate(new UpdateAreaServiceCharge.Command(1, 0m, 100m))
            .IsValid.Should().BeTrue();
}
