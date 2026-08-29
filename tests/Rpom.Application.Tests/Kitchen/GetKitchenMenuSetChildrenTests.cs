using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Kitchen.GetKitchenMenu;
using Rpom.Domain.Access;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>
///     A set menu's children, as the kitchen menu reports them, cover BOTH kinds of SetMenuDetail:
///     COMPONENT dishes and CHOICE_CATEGORY options. The lock board builds its combo↔child index
///     from this one list, so an option missing here gets no combo badge, no "lock containing
///     combos" prompt, and therefore never sends LockContainingSetMenus — its lock lands as
///     à-la-carte-only and the cashier keeps offering it inside the combo.
/// </summary>
public sealed class GetKitchenMenuSetChildrenTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _stationId, _areaId;
    private int _setWithComponentId, _setViaModifierOnlyId;
    private int _componentId, _optionAId, _optionBId, _optionSoloId, _inactiveOptionId;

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
    public async Task Set_children_cover_components_and_modifier_options_alike()
    {
        GetKitchenMenu.MenuItem set = await SetAsync(_setWithComponentId);

        set.ComponentItemIds.Should().BeEquivalentTo(new[] { _componentId, _optionAId, _optionBId });
    }

    [Fact]
    public async Task Set_reachable_only_through_a_modifier_option_is_listed()
    {
        // The set menu itself has no KitchenStationId and no COMPONENT at all — its only tie to this
        // station is one choice-category option. ItemAreaLockSupport.ResolveAsync already accepts a
        // set menu on exactly this basis, so the board has to show it or the lock is unreachable.
        GetKitchenMenu.MenuItem set = await SetAsync(_setViaModifierOnlyId);

        set.ComponentItemIds.Should().Equal(_optionSoloId);
    }

    [Fact]
    public async Task Deactivated_option_is_not_a_child()
    {
        GetKitchenMenu.MenuItem set = await SetAsync(_setWithComponentId);

        set.ComponentItemIds.Should().NotContain(_inactiveOptionId);
    }

    private async Task<GetKitchenMenu.MenuItem> SetAsync(int setItemId)
    {
        var result = await new GetKitchenMenu.Handler(_ctx, Staff())
            .Handle(new GetKitchenMenu.Query(_areaId), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        return result.Value.Items.Single(i => i.ItemId == setItemId);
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

        Item Dish(string code, string name, bool routed = true, bool active = true) => new()
        {
            Code = code, Name = name, BaseUom = uom, VatPercent = 0m, IsStockable = false,
            HasRecipe = false, KitchenStation = routed ? station : null, IsActive = active,
            CreatedAt = now, UpdatedAt = now,
        };

        // Set 1 reaches the station through a COMPONENT; set 2 only through a choice-category option.
        var setWithComponent = Dish("SET1", "Set có component", routed: false);
        var setViaModifierOnly = Dish("SET2", "Set chỉ có option", routed: false);
        var component = Dish("C1", "Món chính");
        var optionA = Dish("O1", "Option A");
        var optionB = Dish("O2", "Option B");
        var optionSolo = Dish("O3", "Option đơn");
        var inactiveOption = Dish("O4", "Option đã tắt");

        _ctx.AddRange(role, staff, station, uom, counter, area, cat,
            setWithComponent, setViaModifierOnly, component, optionA, optionB, optionSolo, inactiveOption);
        await _ctx.SaveChangesAsync();

        cat.Path = cat.Id.ToString();  // serving-area resolution parses Path → menu category ids
        _ctx.Add(new AreaMenuCategory { AreaId = area.Id, CategoryId = cat.Id, CreatedAt = now });
        foreach (Item i in new[] { setWithComponent, setViaModifierOnly, component, optionA, optionB, optionSolo, inactiveOption })
            _ctx.Add(new ItemCategory { ItemId = i.Id, CategoryId = cat.Id, IsMain = true, CreatedAt = now });

        var ccMixed = new ChoiceCategory { Name = "Chọn kèm", MinChoice = 1, MaxChoice = 1, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var ccSolo = new ChoiceCategory { Name = "Chọn món", MinChoice = 1, MaxChoice = 1, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(
            new SetMenu { ItemId = setWithComponent.Id, CreatedAt = now, UpdatedAt = now },
            new SetMenu { ItemId = setViaModifierOnly.Id, CreatedAt = now, UpdatedAt = now },
            ccMixed, ccSolo);
        await _ctx.SaveChangesAsync();

        Modifier Option(ChoiceCategory cc, Item item, short order, bool active = true) => new()
        {
            ChoiceCategoryId = cc.Id, ItemId = item.Id, ExtraPrice = 0m,
            MinPerModifier = 0, MaxPerModifier = 1, DisplayOrder = order, IsActive = active,
            CreatedAt = now, UpdatedAt = now,
        };

        _ctx.AddRange(
            Option(ccMixed, optionA, 1),
            Option(ccMixed, optionB, 2),
            Option(ccMixed, inactiveOption, 3, active: false),
            Option(ccSolo, optionSolo, 1),
            new SetMenuDetail
            {
                SetMenuItemId = setWithComponent.Id, DetailType = SetMenuDetailType.Component,
                ComponentItemId = component.Id, Quantity = 1m, IsFixed = true,
                DisplayOrder = 1, CreatedAt = now, UpdatedAt = now,
            },
            new SetMenuDetail
            {
                SetMenuItemId = setWithComponent.Id, DetailType = SetMenuDetailType.ChoiceCategory,
                ChoiceCategoryId = ccMixed.Id, DisplayOrder = 2, CreatedAt = now, UpdatedAt = now,
            },
            new SetMenuDetail
            {
                SetMenuItemId = setViaModifierOnly.Id, DetailType = SetMenuDetailType.ChoiceCategory,
                ChoiceCategoryId = ccSolo.Id, DisplayOrder = 1, CreatedAt = now, UpdatedAt = now,
            });
        await _ctx.SaveChangesAsync();

        _stationId = station.Id;
        _areaId = area.Id;
        _setWithComponentId = setWithComponent.Id;
        _setViaModifierOnlyId = setViaModifierOnly.Id;
        _componentId = component.Id;
        _optionAId = optionA.Id;
        _optionBId = optionB.Id;
        _optionSoloId = optionSolo.Id;
        _inactiveOptionId = inactiveOption.Id;
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.KitchenStationId.Returns(_stationId);
        return s;
    }
}
