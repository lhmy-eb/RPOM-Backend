using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Ai.LockSuggestions.ApproveLockSuggestion;
using Rpom.Application.Ai.LockSuggestions.RejectLockSuggestion;
using Rpom.Application.Kitchen.LockIngredient;
using Rpom.Application.Kitchen.LockItemArea;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

/// <summary>
///     Approve/Reject flow for AI lock-suggestions (Task 12). The two critical rules under test:
///     approval locks strictly through <see cref="LockItemArea"/> (never a hand-written ItemAreaLock row),
///     and a dish already off-sale via an ingredient lock counts as approval SUCCESS, not failure.
/// </summary>
public sealed class ApproveLockSuggestionTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId, _stationId, _dish1Id, _dish2Id, _materialId, _areaId;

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
    public async Task ApprovesAllLlmLines()
    {
        long suggestionId = await SeedSuggestionAsync([(_dish1Id, true), (_dish2Id, true)]);

        var result = await ApproveHandler().Handle(
            new ApproveLockSuggestion.Command(suggestionId, ItemIds: null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().HaveCount(2);
        result.Value.Lines.Should().OnlyContain(l => l.Outcome == "LOCKED");

        var suggestion = await _ctx.LockSuggestions.Include(s => s.Items).SingleAsync(s => s.Id == suggestionId);
        suggestion.Status.Should().Be(LockSuggestionStatus.Approved);
        suggestion.Items.Should().OnlyContain(i => i.IsApproved == true);
        suggestion.ReviewedByStaffId.Should().Be(_staffId);
        suggestion.ReviewedAt.Should().NotBeNull();

        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _dish1Id)).Should().BeTrue();
        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _dish2Id)).Should().BeTrue();
    }

    [Fact]
    public async Task PartialApprove_MarksOthersFalse()
    {
        long suggestionId = await SeedSuggestionAsync([(_dish1Id, true), (_dish2Id, true)]);

        var result = await ApproveHandler().Handle(
            new ApproveLockSuggestion.Command(suggestionId, ItemIds: [_dish1Id]), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().ContainSingle(l => l.ItemId == _dish1Id && l.Outcome == "LOCKED");

        var suggestion = await _ctx.LockSuggestions.Include(s => s.Items).SingleAsync(s => s.Id == suggestionId);
        suggestion.Items.Single(i => i.ItemId == _dish1Id).IsApproved.Should().BeTrue();
        suggestion.Items.Single(i => i.ItemId == _dish2Id).IsApproved.Should().BeFalse();

        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _dish1Id)).Should().BeTrue();
        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _dish2Id)).Should().BeFalse();
    }

    [Fact]
    public async Task IngredientLocked_CountsAsSuccess()
    {
        // Pre-lock dish1 through the REAL LockIngredient handler (not a hand-inserted ItemAreaLock) —
        // this is what genuinely proves the Item.LockedByIngredient path.
        var lockResult = await new LockIngredient.Handler(_ctx, Staff(), Clock(), Version())
            .Handle(new LockIngredient.Command(_materialId, "Hết nguyên liệu"), CancellationToken.None);
        lockResult.IsSuccess.Should().BeTrue();
        (await _ctx.ItemAreaLocks.AnyAsync(l => l.ItemId == _dish1Id && l.IsIngredientLock)).Should().BeTrue();

        long suggestionId = await SeedSuggestionAsync([(_dish1Id, true)]);

        var result = await ApproveHandler().Handle(
            new ApproveLockSuggestion.Command(suggestionId, ItemIds: null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().ContainSingle(l => l.ItemId == _dish1Id && l.Outcome == "ALREADY_INGREDIENT_LOCKED");

        var suggestion = await _ctx.LockSuggestions.Include(s => s.Items).SingleAsync(s => s.Id == suggestionId);
        suggestion.Status.Should().Be(LockSuggestionStatus.Approved);
        suggestion.Items.Single().IsApproved.Should().BeTrue();
    }

    [Fact]
    public async Task Expired_Fails()
    {
        long suggestionId = await SeedSuggestionAsync(
            [(_dish1Id, true)], expiresAt: DateTime.UtcNow.AddMinutes(-5));

        var result = await ApproveHandler().Handle(
            new ApproveLockSuggestion.Command(suggestionId, ItemIds: null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(LockSuggestionErrors.Expired.Code);
    }

    [Fact]
    public async Task NotReady_Fails()
    {
        long suggestionId = await SeedSuggestionAsync(
            [(_dish1Id, true)], status: LockSuggestionStatus.Pending);

        var result = await ApproveHandler().Handle(
            new ApproveLockSuggestion.Command(suggestionId, ItemIds: null), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(LockSuggestionErrors.NotReady.Code);
    }

    [Fact]
    public async Task Reject_MarksAllFalse()
    {
        long suggestionId = await SeedSuggestionAsync([(_dish1Id, true), (_dish2Id, false)]);

        var result = await new RejectLockSuggestion.Handler(_ctx, Staff(), Clock())
            .Handle(new RejectLockSuggestion.Command(suggestionId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();

        var suggestion = await _ctx.LockSuggestions.Include(s => s.Items).SingleAsync(s => s.Id == suggestionId);
        suggestion.Status.Should().Be(LockSuggestionStatus.Rejected);
        suggestion.Items.Should().OnlyContain(i => i.IsApproved == false);
        suggestion.ReviewedByStaffId.Should().Be(_staffId);
        (await _ctx.ItemAreaLocks.AnyAsync()).Should().BeFalse();
    }

    // ---------- helpers ----------

    private ApproveLockSuggestion.Handler ApproveHandler() =>
        new(_ctx, FakeSender(), Staff(), Clock());

    /// <summary>
    ///     Routes LockItemArea.Command to the REAL handler against the same DbContext — approval must
    ///     never write ItemAreaLock rows by hand, only through this call path.
    /// </summary>
    private ISender FakeSender()
    {
        var sender = Substitute.For<ISender>();
        sender.Send(Arg.Any<LockItemArea.Command>(), Arg.Any<CancellationToken>())
            .Returns(ci => new LockItemArea.Handler(_ctx, Staff(), Clock(), Version())
                .Handle((LockItemArea.Command)ci[0], (CancellationToken)ci[1]));
        return sender;
    }

    private async Task<long> SeedSuggestionAsync(
        (int ItemId, bool InLlm)[] items,
        string status = LockSuggestionStatus.Ready,
        DateTime? expiresAt = null)
    {
        var now = DateTime.UtcNow;
        var suggestion = new LockSuggestion
        {
            Status = status,
            HorizonUntil = now.AddHours(4),
            HorizonBasis = "Test horizon",
            OrProjectedGain = 500_000m,
            CreatedAt = now,
            ExpiresAt = expiresAt ?? now.AddHours(4),
        };
        int sort = 0;
        foreach (var (itemId, inLlm) in items)
        {
            suggestion.Items.Add(new LockSuggestionItem
            {
                ItemId = itemId,
                PrimaryIngredientId = _materialId,
                ValueDensity = 1m,
                ProjectedConsumption = 1m,
                RevenueShare = 1m,
                InOrRecommendation = true,
                InLlmRecommendation = inLlm,
                AiReason = "gợi ý test",
                SortOrder = ++sort,
                CreatedAt = now,
            });
        }
        _ctx.LockSuggestions.Add(suggestion);
        await _ctx.SaveChangesAsync();
        return suggestion.Id;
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
        var cat = new Category { Code = "MAIN", Name = "Món chính", Path = "0", Level = 0, DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var dish1 = new Item { Code = "D1", Name = "Món 1", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var dish2 = new Item { Code = "D2", Name = "Món 2", BaseUom = uom, VatPercent = 0m, IsStockable = false, HasRecipe = true, KitchenStation = station, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var material = new Item { Code = "MAT", Name = "Nguyên liệu", BaseUom = uom, VatPercent = 0m, IsStockable = true, HasRecipe = false, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(role, staff, station, uom, counter, area, cat, dish1, dish2, material);
        await _ctx.SaveChangesAsync();

        cat.Path = cat.Id.ToString(); // serving-area resolution parses Path → menu category ids
        _ctx.Add(new AreaMenuCategory { AreaId = area.Id, CategoryId = cat.Id, CreatedAt = now });
        _ctx.AddRange(
            new ItemCategory { ItemId = dish1.Id, CategoryId = cat.Id, IsMain = true, CreatedAt = now },
            new ItemCategory { ItemId = dish2.Id, CategoryId = cat.Id, IsMain = true, CreatedAt = now });
        _ctx.Add(new BomLine
        {
            SellableItemId = dish1.Id,
            MaterialItemId = material.Id,
            Quantity = 1m,
            Uom = uom,
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id; _stationId = station.Id; _areaId = area.Id;
        _dish1Id = dish1.Id; _dish2Id = dish2.Id; _materialId = material.Id;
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
