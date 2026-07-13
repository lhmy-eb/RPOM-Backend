using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Kitchen.UnlockItemArea;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>UnlockItemArea must 409 (not 200) when nothing can be unlocked — e.g. item still ingredient-locked.</summary>
public sealed class UnlockItemAreaRejectTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _stationId, _dishId, _materialId;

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

    // Dish's BOM material is ingredient-locked → unlocking the dish must fail with 409 + the material listed,
    // NOT a 200 that leaves the lock in place.
    [Fact]
    public async Task Unlock_Item_Still_IngredientLocked_Returns_409_With_List()
    {
        _ctx.IngredientLocks.Add(new IngredientLock { ItemId = _materialId, LockedByStaffId = _staffId, LockedAt = DateTime.UtcNow });
        await _ctx.SaveChangesAsync();

        var res = await new UnlockItemArea.Handler(_ctx, Staff(), Clock(), Version())
            .Handle(new UnlockItemArea.Command(_dishId, null, AllServingAreas: true, null), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Type.Should().Be(ErrorType.Conflict);
        res.Error.Code.Should().Be("Item.IngredientsNotAvailable");
        res.Error.Description.Should().Contain("Thịt");
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "KITCHEN", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "k", PasswordHash = "x", FullName = "Bếp", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var station = new KitchenStation { Code = "KA", Name = "Bếp", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var uom = new Uom { Code = "u", Name = "Đơn vị", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dish = new Item { Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var material = new Item { Code = "MEAT", Name = "Thịt", BaseUom = uom, VatPercent = 0m, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, station, uom, dish, material);
        await _ctx.SaveChangesAsync();

        _ctx.Add(new BomLine { SellableItemId = dish.Id, MaterialItemId = material.Id, Quantity = 1m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _stationId = station.Id; _dishId = dish.Id; _materialId = material.Id;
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
