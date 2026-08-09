using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Items.CreateUomConversion;
using Rpom.Application.Items.UpdateItem;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Items;

/// <summary>
///     Item.BaseUomId is the unit ItemUomConversion factors, ItemStock, the StockMovement
///     ledger and BomLine quantities are all denominated in, and none of them record which
///     unit they were written under. Changing it would redenominate existing data rather
///     than convert it, so UpdateItem refuses. Its mirror: a conversion row for the base
///     unit itself is refused too, since UomConverter short-circuits before reading the
///     table and such a row could never take effect.
/// </summary>
public sealed class UpdateItemBaseUomTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _itemId, _kgUomId, _gamUomId, _categoryId;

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
    public async Task Update_WithDifferentBaseUom_IsRejected()
    {
        Result<UpdateItem.Response> result = await UpdateAsync(baseUomId: _gamUomId);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(ItemErrors.BaseUomImmutable);

        // Rejected before any write — the stored unit is untouched.
        _ctx.ChangeTracker.Clear();
        int stored = await _ctx.Items.Where(i => i.Id == _itemId).Select(i => i.BaseUomId).FirstAsync();
        stored.Should().Be(_kgUomId);
    }

    [Fact]
    public async Task Update_WithUnchangedBaseUom_Succeeds()
    {
        Result<UpdateItem.Response> result = await UpdateAsync(baseUomId: _kgUomId, name: "Bò Úc");

        result.IsSuccess.Should().BeTrue();
        result.Value.BaseUomId.Should().Be(_kgUomId);
        result.Value.Name.Should().Be("Bò Úc");
    }

    [Fact]
    public async Task CreateConversion_ForTheBaseUomItself_IsRejected()
    {
        var handler = new CreateUomConversion.Handler(
            _ctx, CurrentStaff(), Clock(), Substitute.For<IVersionService>());

        Result<CreateUomConversion.Response> result = await handler.Handle(
            new CreateUomConversion.Command(_itemId, _kgUomId, 1m, true), default);

        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(ItemUomConversionErrors.SameAsBaseUom);
    }

    // ---------- helpers ----------

    private async Task<Result<UpdateItem.Response>> UpdateAsync(int baseUomId, string name = "Bò")
    {
        var handler = new UpdateItem.Handler(
            _ctx, CurrentStaff(), Clock(), Substitute.For<IVersionService>());

        return await handler.Handle(
            new UpdateItem.Command(
                _itemId, "BO", name, null, null, baseUomId, 8m,
                IsStockable: true, HasRecipe: false, LowStockThreshold: null,
                KitchenStationId: null, PrepMinutes: null, IsActive: true,
                Categories: [new UpdateItem.CategoryInput(_categoryId, IsMain: true)]),
            default);
    }

    private ICurrentStaff CurrentStaff()
    {
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(_staffId);
        return staff;
    }

    private static IDateTimeProvider Clock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(new DateTime(2026, 8, 9, 0, 0, 0, DateTimeKind.Utc));
        return clock;
    }

    private async Task SeedAsync()
    {
        DateTime now = new(2026, 8, 9, 0, 0, 0, DateTimeKind.Utc);

        var role = new Role { Code = "MGR", Name = "Quản lý", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "m", PasswordHash = "x", FullName = "Quản lý", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };

        var kg = new Uom { Code = "kg", Name = "Kilogam", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var gam = new Uom { Code = "g", Name = "Gam", IsActive = true, CreatedAt = now, UpdatedAt = now };

        // Deliberately NOT under HANG_BAN — keeps PrepMinutes optional for a raw material.
        var category = new Category { Code = "NVL", Name = "Nguyên vật liệu", Path = "/NVL/", Level = 0, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var item = new Item { Code = "BO", Name = "Bò", BaseUom = kg, VatPercent = 8m, IsStockable = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        item.ItemCategories.Add(new ItemCategory { Category = category, IsMain = true, CreatedAt = now });

        _ctx.AddRange(role, staff, kg, gam, category, item);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id;
        _itemId = item.Id;
        _kgUomId = kg.Id;
        _gamUomId = gam.Id;
        _categoryId = category.Id;
    }
}
