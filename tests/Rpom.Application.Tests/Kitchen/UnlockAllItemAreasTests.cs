using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Kitchen.UnlockAllItemAreas;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     Bulk unlock: clears every F5 lock of the current station across all areas, skips items whose ingredient
///     is still locked, and — unlike per-item unlock — emits NO StaffNotification.
/// </summary>
public sealed class UnlockAllItemAreasTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _stationId, _otherStationId;
    private int _dishAId, _dishBId, _recipeDishId, _materialId, _otherStationDishId;
    private int _area1Id, _area2Id;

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
    public async Task UnlockAll_RemovesStationF5Locks_SkipsIngredientBlocked_NoNotification()
    {
        var now = DateTime.UtcNow;
        // F5 locks: dishA @area1+area2, dishB @area1, recipeDish @area1, other-station dish @area1.
        _ctx.ItemAreaLocks.AddRange(
            F5(_dishAId, _area1Id), F5(_dishAId, _area2Id),
            F5(_dishBId, _area1Id),
            F5(_recipeDishId, _area1Id),
            F5(_otherStationDishId, _area1Id));
        // recipeDish's material is ingredient-locked → recipeDish must be skipped.
        _ctx.IngredientLocks.Add(new IngredientLock { ItemId = _materialId, LockedByStaffId = _staffId, LockedAt = now });
        await _ctx.SaveChangesAsync();

        var res = await new UnlockAllItemAreas.Handler(_ctx, Staff(), Clock(), Version())
            .Handle(new UnlockAllItemAreas.Command(null), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        // dishA (2 areas) + dishB (1) unlocked = 3 lock rows, 2 items.
        res.Value.UnlockedLockCount.Should().Be(3);
        res.Value.UnlockedItemIds.Should().BeEquivalentTo([_dishAId, _dishBId]);
        // recipeDish skipped with its blocking material listed.
        res.Value.Skipped.Should().ContainSingle(s => s.ItemId == _recipeDishId
            && s.LockedMaterials.Any(m => m.MaterialItemId == _materialId));

        var remaining = await _ctx.ItemAreaLocks.Select(l => l.ItemId).ToListAsync();
        remaining.Should().BeEquivalentTo([_recipeDishId, _otherStationDishId]); // kept: blocked + other station
        // No cashier/order-staff notification for bulk unlock.
        (await _ctx.StaffNotifications.CountAsync()).Should().Be(0);
        (await _ctx.AuditLogs.CountAsync(a => a.Action == "ITEM_UNLOCK_ALL")).Should().Be(1);
    }

    [Fact]
    public async Task UnlockAll_NothingLocked_IsIdempotent()
    {
        var res = await new UnlockAllItemAreas.Handler(_ctx, Staff(), Clock(), Version())
            .Handle(new UnlockAllItemAreas.Command(null), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.UnlockedLockCount.Should().Be(0);
        res.Value.UnlockedItemIds.Should().BeEmpty();
        (await _ctx.AuditLogs.CountAsync(a => a.Action == "ITEM_UNLOCK_ALL")).Should().Be(0);
    }

    private ItemAreaLock F5(int itemId, int areaId) => new()
    {
        ItemId = itemId, AreaId = areaId, LockedByStaffId = _staffId, LockedAt = DateTime.UtcNow, IsIngredientLock = false
    };

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "KITCHEN", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "k", PasswordHash = "x", FullName = "Bếp", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var station = new KitchenStation { Code = "KA", Name = "Bếp A", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var otherStation = new KitchenStation { Code = "KB", Name = "Bếp B", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var uom = new Uom { Code = "u", Name = "Đơn vị", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area1 = new Area { Counter = counter, Name = "Khu 1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area2 = new Area { Counter = counter, Name = "Khu 2", DisplayOrder = 2, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var dishA = new Item { Code = "DA", Name = "Món A", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dishB = new Item { Code = "DB", Name = "Món B", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var recipeDish = new Item { Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var material = new Item { Code = "MEAT", Name = "Thịt", BaseUom = uom, VatPercent = 0m, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var otherDish = new Item { Code = "DC", Name = "Món C", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, KitchenStation = otherStation, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, station, otherStation, uom, counter, area1, area2, dishA, dishB, recipeDish, material, otherDish);
        await _ctx.SaveChangesAsync();

        _ctx.Add(new BomLine { SellableItemId = recipeDish.Id, MaterialItemId = material.Id, Quantity = 1m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _stationId = station.Id; _otherStationId = otherStation.Id;
        _dishAId = dishA.Id; _dishBId = dishB.Id; _recipeDishId = recipeDish.Id;
        _materialId = material.Id; _otherStationDishId = otherDish.Id;
        _area1Id = area1.Id; _area2Id = area2.Id;
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        s.KitchenStationId.Returns(_stationId);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }

    private static IVersionService Version() => Substitute.For<IVersionService>();
}
