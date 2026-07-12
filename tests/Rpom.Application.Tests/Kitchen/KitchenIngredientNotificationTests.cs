using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Kitchen.GetUnreadKitchenNotificationCount;
using Rpom.Application.Kitchen.LockIngredient;
using Rpom.Application.Kitchen.MarkKitchenNotificationsRead;
using Rpom.Domain.Access;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Kitchen;

/// <summary>Kitchen ingredient lock → broadcast KitchenNotification to all stations + per-staff read cursor.</summary>
public sealed class KitchenIngredientNotificationTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffA, _staffB, _stationId, _materialId;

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
    public async Task Lock_Ingredient_Broadcasts_And_Read_Cursor_Works()
    {
        // Station A staff locks an ingredient.
        var lockRes = await new LockIngredient.Handler(_ctx, Staff(_staffA, _stationId), Clock(), Version())
            .Handle(new LockIngredient.Command(_materialId, "hết thịt"), CancellationToken.None);
        lockRes.IsSuccess.Should().BeTrue();

        // A KitchenNotification broadcast row exists, tagged with the origin station + item.
        var notif = await _ctx.KitchenNotifications.SingleAsync();
        notif.Type.Should().Be(KitchenNotificationType.IngredientLock);
        notif.RefItemId.Should().Be(_materialId);
        notif.CreatedByKitchenStationId.Should().Be(_stationId);

        // Staff B (different staff, no cursor yet) sees it as unread.
        var unreadB = await new GetUnreadKitchenNotificationCount.Handler(_ctx, Staff(_staffB, _stationId))
            .Handle(new GetUnreadKitchenNotificationCount.Query(), CancellationToken.None);
        unreadB.Value.UnreadCount.Should().Be(1);

        // Staff B marks read → unread back to 0; cursor advanced.
        var mark = await new MarkKitchenNotificationsRead.Handler(_ctx, Staff(_staffB, _stationId), Clock())
            .Handle(new MarkKitchenNotificationsRead.Command(null), CancellationToken.None);
        mark.Value.LastReadId.Should().Be(notif.Id);

        var unreadAfter = await new GetUnreadKitchenNotificationCount.Handler(_ctx, Staff(_staffB, _stationId))
            .Handle(new GetUnreadKitchenNotificationCount.Query(), CancellationToken.None);
        unreadAfter.Value.UnreadCount.Should().Be(0);
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "KITCHEN", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a = new StaffAccount { Username = "a", PasswordHash = "x", FullName = "Bếp A", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var b = new StaffAccount { Username = "b", PasswordHash = "x", FullName = "Bếp B", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var station = new KitchenStation { Code = "BEP", Name = "Bếp Nóng", IsActive = true, CreatedAt = now, UpdatedAt = now };

        var uom = new Uom { Code = "kg", Name = "Kg", IsActive = true, CreatedAt = now, UpdatedAt = now };
        var material = new Item { Code = "MEAT", Name = "Thịt bò", BaseUom = uom, VatPercent = 0m, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dish = new Item { Code = "PHO", Name = "Phở", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, a, b, station, uom, material, dish);
        await _ctx.SaveChangesAsync();

        _ctx.Add(new BomLine { SellableItemId = dish.Id, MaterialItemId = material.Id, Quantity = 1m, UomId = uom.Id, IsActive = true, CreatedAt = now, UpdatedAt = now });
        await _ctx.SaveChangesAsync();

        _staffA = a.Id; _staffB = b.Id; _stationId = station.Id; _materialId = material.Id;
    }

    private static ICurrentStaff Staff(int staffId, int stationId)
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(staffId);
        s.KitchenStationId.Returns(stationId);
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
