using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Kitchen.AutoUnlockAllItems;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     Day-rollover auto-unlock: config-gated; when on, clears ALL item locks (F5 + ingredient-cascade)
///     regardless of ingredient, keeps IngredientLock rows, and emits NO StaffNotification.
/// </summary>
public sealed class AutoUnlockAllItemsTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _dishId, _cascadeDishId, _materialId, _areaId;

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
    public async Task Enabled_RemovesAllItemLocks_KeepsIngredientLocks_NoNotification()
    {
        await SeedLocksAsync();

        var res = await new AutoUnlockAllItems.Handler(_ctx, Config(true), Clock(), Version())
            .Handle(new AutoUnlockAllItems.Command(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Enabled.Should().BeTrue();
        res.Value.RemovedLockCount.Should().Be(2);              // F5 + ingredient-cascade
        (await _ctx.ItemAreaLocks.CountAsync()).Should().Be(0); // all item locks gone (ignores ingredient)
        (await _ctx.IngredientLocks.CountAsync()).Should().Be(1); // ingredient flag kept
        (await _ctx.StaffNotifications.CountAsync()).Should().Be(0);
        (await _ctx.AuditLogs.CountAsync(a => a.Action == "ITEM_UNLOCK_ALL_AUTO")).Should().Be(1);
    }

    [Fact]
    public async Task Disabled_NoOp()
    {
        await SeedLocksAsync();

        var res = await new AutoUnlockAllItems.Handler(_ctx, Config(false), Clock(), Version())
            .Handle(new AutoUnlockAllItems.Command(), CancellationToken.None);

        res.Value.Enabled.Should().BeFalse();
        res.Value.RemovedLockCount.Should().Be(0);
        (await _ctx.ItemAreaLocks.CountAsync()).Should().Be(2); // untouched
        (await _ctx.AuditLogs.CountAsync(a => a.Action == "ITEM_UNLOCK_ALL_AUTO")).Should().Be(0);
    }

    [Fact]
    public async Task Enabled_NothingLocked_IsIdempotent()
    {
        var res = await new AutoUnlockAllItems.Handler(_ctx, Config(true), Clock(), Version())
            .Handle(new AutoUnlockAllItems.Command(), CancellationToken.None);

        res.Value.Enabled.Should().BeTrue();
        res.Value.RemovedLockCount.Should().Be(0);
        (await _ctx.AuditLogs.CountAsync(a => a.Action == "ITEM_UNLOCK_ALL_AUTO")).Should().Be(0);
    }

    private async Task SeedLocksAsync()
    {
        var now = DateTime.UtcNow;
        _ctx.ItemAreaLocks.AddRange(
            new ItemAreaLock { ItemId = _dishId, AreaId = _areaId, LockedByStaffId = _staffId, LockedAt = now, IsIngredientLock = false },
            new ItemAreaLock { ItemId = _cascadeDishId, AreaId = _areaId, LockedByStaffId = _staffId, LockedAt = now, IsIngredientLock = true });
        _ctx.IngredientLocks.Add(new IngredientLock { ItemId = _materialId, LockedByStaffId = _staffId, LockedAt = now });
        await _ctx.SaveChangesAsync();
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "KITCHEN", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "k", PasswordHash = "x", FullName = "Bếp", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var station = new KitchenStation { Code = "KA", Name = "Bếp", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var uom = new Uom { Code = "u", Name = "Đơn vị", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "Khu 1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dish = new Item { Code = "D1", Name = "Món 1", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cascadeDish = new Item { Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var material = new Item { Code = "MEAT", Name = "Thịt", BaseUom = uom, VatPercent = 0m, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, station, uom, counter, area, dish, cascadeDish, material);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _dishId = dish.Id; _cascadeDishId = cascadeDish.Id; _materialId = material.Id; _areaId = area.Id;
    }

    private static IConfigValueService Config(bool enabled)
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.KitchenAutoUnlockAllOnNewDay, Arg.Any<CancellationToken>())
            .Returns(enabled ? "true" : "false");
        return c;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }

    private static IVersionService Version() => Substitute.For<IVersionService>();
}
