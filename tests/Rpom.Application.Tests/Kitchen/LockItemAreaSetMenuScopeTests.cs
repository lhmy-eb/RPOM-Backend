using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Kitchen.LockItemArea;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     Set-menu scope of F5 locks: locking a modifier WITHOUT the set-menu option leaves the set menu usable
///     (AppliesToSetMenu=false); WITH the option it removes only that option unless it's the last one in the
///     choice category, in which case the whole set menu gets locked.
/// </summary>
public sealed class LockItemAreaSetMenuScopeTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _stationId, _setMenuItemId, _m1Id, _m2Id, _areaId;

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
    public async Task LockModifier_WithoutSetMenuOption_LeavesSetMenuUsable()
    {
        var res = await Handler().Handle(
            new LockItemArea.Command(_m1Id, null, AllServingAreas: true, LockContainingSetMenus: false, null),
            CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.LockedSetMenuItemIds.Should().BeEmpty();

        var m1Lock = await _ctx.ItemAreaLocks.SingleAsync(l => l.ItemId == _m1Id);
        m1Lock.AppliesToSetMenu.Should().BeFalse();     // à-la-carte only
        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _setMenuItemId)).Should().BeFalse();
    }

    [Fact]
    public async Task LockModifier_WithSetMenuOption_NotLast_LocksOptionOnly()
    {
        var res = await Handler().Handle(
            new LockItemArea.Command(_m1Id, null, AllServingAreas: true, LockContainingSetMenus: true, null),
            CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.LockedSetMenuItemIds.Should().BeEmpty(); // m2 still open → set menu not locked

        var m1Lock = await _ctx.ItemAreaLocks.SingleAsync(l => l.ItemId == _m1Id);
        m1Lock.AppliesToSetMenu.Should().BeTrue();
        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _setMenuItemId)).Should().BeFalse();
    }

    [Fact]
    public async Task LockLastModifier_WithSetMenuOption_LocksSetMenu()
    {
        await Handler().Handle(
            new LockItemArea.Command(_m1Id, null, AllServingAreas: true, LockContainingSetMenus: true, null),
            CancellationToken.None);

        var res = await Handler().Handle(
            new LockItemArea.Command(_m2Id, null, AllServingAreas: true, LockContainingSetMenus: true, null),
            CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.LockedSetMenuItemIds.Should().Contain(_setMenuItemId);

        var setLock = await _ctx.ItemAreaLocks.SingleAsync(l => l.ItemId == _setMenuItemId);
        setLock.AppliesToSetMenu.Should().BeTrue();
    }

    private LockItemArea.Handler Handler() => new(_ctx, Staff(), Clock(), Version());

    /// <summary>
    ///     Cascade khoá do nguyên liệu là THEO TỪNG AREA với set menu, nên guard "đang khoá do nguyên liệu"
    ///     phải xét đúng area đang thao tác. Trước đây nó hỏi "có dòng nào ở bất kỳ area nào không" → một
    ///     set menu bị nguyên liệu khoá ở Khu 1 thì không khoá tay được ở Khu 2 nữa.
    /// </summary>
    [Fact]
    public async Task IngredientLockInAnotherArea_DoesNotBlockManualLockHere()
    {
        int otherAreaId = await AddServingAreaAsync("Khu 2");
        await AddIngredientLockAsync(_setMenuItemId, _areaId);

        var res = await Handler().Handle(
            new LockItemArea.Command(_setMenuItemId, [otherAreaId], AllServingAreas: false,
                LockContainingSetMenus: false, null),
            CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _setMenuItemId && l.AreaId == otherAreaId))
            .Should().BeTrue();
    }

    [Fact]
    public async Task IngredientLockInThisArea_StillBlocksManualLock()
    {
        await AddIngredientLockAsync(_setMenuItemId, _areaId);

        var res = await Handler().Handle(
            new LockItemArea.Command(_setMenuItemId, [_areaId], AllServingAreas: false,
                LockContainingSetMenus: false, null),
            CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Item.LockedByIngredient");
    }

    /// <summary>Thêm một Area nữa phục vụ cùng Category → set menu serve ở cả hai khu.</summary>
    private async Task<int> AddServingAreaAsync(string name)
    {
        var now = DateTime.UtcNow;
        int counterId = await _ctx.Counters.Select(c => c.Id).FirstAsync();
        int catId = await _ctx.Categories.Select(c => c.Id).FirstAsync();
        var area = new Area
        {
            CounterId = counterId, Name = name, DisplayOrder = 2, IsActive = true,
            CreatedAt = now, UpdatedAt = now,
        };
        _ctx.Add(area);
        await _ctx.SaveChangesAsync();
        _ctx.Add(new AreaMenuCategory { AreaId = area.Id, CategoryId = catId, CreatedAt = now });
        await _ctx.SaveChangesAsync();
        return area.Id;
    }

    /// <summary>Dòng khoá do cascade nguyên liệu, đúng như LockIngredient tạo ra.</summary>
    private async Task AddIngredientLockAsync(int itemId, int areaId)
    {
        _ctx.Add(new ItemAreaLock
        {
            ItemId = itemId,
            AreaId = areaId,
            LockedByStaffId = _staffId,
            LockedAt = DateTime.UtcNow,
            IsIngredientLock = true,
            AppliesToSetMenu = true,
        });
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
        var cat = new Category { Code = "COMBO", Name = "Combo", Path = "0", Level = 0, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var setItem = new Item { Code = "SET", Name = "Set A", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var m1 = new Item { Code = "M1", Name = "Option 1", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var m2 = new Item { Code = "M2", Name = "Option 2", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = false, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, station, uom, counter, area, cat, setItem, m1, m2);
        await _ctx.SaveChangesAsync();

        cat.Path = cat.Id.ToString();  // serving-area resolution parses Path → menu category ids
        _ctx.Add(new AreaMenuCategory { AreaId = area.Id, CategoryId = cat.Id, CreatedAt = now });
        _ctx.AddRange(
            new ItemCategory { ItemId = setItem.Id, CategoryId = cat.Id, IsMain = true, CreatedAt = now },
            new ItemCategory { ItemId = m1.Id, CategoryId = cat.Id, IsMain = true, CreatedAt = now },
            new ItemCategory { ItemId = m2.Id, CategoryId = cat.Id, IsMain = true, CreatedAt = now });

        var setMenu = new SetMenu { ItemId = setItem.Id, CreatedAt = now, UpdatedAt = now };
        var cc = new ChoiceCategory { Name = "Chọn món", MinChoice = 1, MaxChoice = 1, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(setMenu, cc);
        await _ctx.SaveChangesAsync();

        _ctx.AddRange(
            new Modifier { ChoiceCategoryId = cc.Id, ItemId = m1.Id, ExtraPrice = 0m, MinPerModifier = 0, MaxPerModifier = 1, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new Modifier { ChoiceCategoryId = cc.Id, ItemId = m2.Id, ExtraPrice = 0m, MinPerModifier = 0, MaxPerModifier = 1, DisplayOrder = 2, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new SetMenuDetail { SetMenuItemId = setItem.Id, DetailType = SetMenuDetailType.ChoiceCategory, ChoiceCategoryId = cc.Id, DisplayOrder = 1, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _stationId = station.Id; _setMenuItemId = setItem.Id;
        _m1Id = m1.Id; _m2Id = m2.Id; _areaId = area.Id;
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
