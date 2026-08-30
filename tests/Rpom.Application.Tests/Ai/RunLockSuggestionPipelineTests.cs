using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Domain.Inventory;
using Rpom.Domain.Menu;
using Rpom.Domain.Operations;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

/// <summary>
///     The OR→LLM pipeline: gate 0 (enabled), interval self-gate, expiry sweep, OR forecast +
///     scarcity + allocation, gate 1 (dedup/supersede), gate 2 (min gain), LLM advisor, safety
///     valve, persistence. Each test spins its own Postgres container (mirrors
///     ListAssignableRolesTests) and seeds only what that scenario needs.
/// </summary>
public sealed class RunLockSuggestionPipelineTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    // now = 15:00, inside Ca Chiều (14:00-22:00) — lets the ExpiresAt boundary assertion
    // exercise the non-wraparound shift branch.
    /// <summary>15:00 GIỜ VIỆT NAM ngày 03/08 — giữa Ca Chiều (14:00–22:00). Ca khai bằng giờ treo
    /// tường VN nên mốc phải quy đổi; 15:00 UTC lại là 22:00 VN, tức đã sang Ca Đêm.</summary>
    private static readonly DateTime Now = new(2026, 8, 3, 8, 0, 0, DateTimeKind.Utc);

    private int _uomId;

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
        await SeedCommonGraphAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    // ── shared FK graph: restaurant hierarchy + shifts + one cash drawer session ──
    private async Task SeedCommonGraphAsync()
    {
        var counter = new Counter { Name = "Quay A", DisplayOrder = 1, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var area = new Area
        {
            Counter = counter, Name = "Tang 1", DisplayOrder = 1, IsActive = true,
            ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = Now, UpdatedAt = Now,
        };
        var table = new Table
        {
            Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available,
            IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        };
        var role = new Role { Code = "CASHIER", Name = "Thu ngan", IsSystemRole = true, IsActive = true, CreatedAt = Now, UpdatedAt = Now };
        var staff = new StaffAccount
        {
            Role = role, Username = "cashier1", PasswordHash = "hash", FullName = "Nguyen Van A",
            IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        };

        var shiftMorning = new Shift
        {
            Code = "S_MORNING", Name = "Ca Sang", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0),
            IsNextDay = false, IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        };
        var shiftAfternoon = new Shift
        {
            Code = "S_AFTERNOON", Name = "Ca Chieu", BeginTime = new TimeOnly(14, 0), EndTime = new TimeOnly(22, 0),
            IsNextDay = false, IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        };
        var shiftNight = new Shift
        {
            Code = "S_NIGHT", Name = "Ca Dem", BeginTime = new TimeOnly(22, 0), EndTime = new TimeOnly(6, 0),
            IsNextDay = true, IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        };

        var drawer = new CashDrawerSession
        {
            Counter = counter, Shift = shiftAfternoon, OpenedByStaff = staff,
            OpenedAt = Now, OpeningCash = 1_000_000m, Status = CashDrawerStatus.Open,
            CreatedAt = Now, UpdatedAt = Now,
        };
        var uom = new Uom { Code = "phan", Name = "Phan", IsActive = true, CreatedAt = Now, UpdatedAt = Now };

        _ctx.AddRange(counter, area, table, role, staff, shiftMorning, shiftAfternoon, shiftNight, drawer, uom);
        await _ctx.SaveChangesAsync();

        _uomId = uom.Id;
        _drawerSessionId = drawer.Id;
        _tableId = table.Id;
        _areaId = area.Id;
        _counterId = counter.Id;
        _shiftAfternoonId = shiftAfternoon.Id;
    }

    private long _drawerSessionId;
    private int _tableId;
    private int _areaId;
    private int _counterId;
    private int _shiftAfternoonId;
    private int _ticketSeq;

    // ── scenario helpers ──────────────────────────────────────────────────────

    private async Task<int> AddItemAsync(string code, bool stockable, bool hasRecipe, decimal? lowStockThreshold = null)
    {
        var item = new Item
        {
            Code = code, Name = code, BaseUomId = _uomId, VatPercent = 0m,
            IsStockable = stockable, HasRecipe = hasRecipe, LowStockThreshold = lowStockThreshold,
            IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        };
        _ctx.Items.Add(item);
        await _ctx.SaveChangesAsync();
        return item.Id;
    }

    private async Task AddBomLineAsync(int sellableItemId, int materialItemId, decimal qty)
    {
        _ctx.BomLines.Add(new BomLine
        {
            SellableItemId = sellableItemId, MaterialItemId = materialItemId, Quantity = qty,
            UomId = _uomId, IsActive = true, CreatedAt = Now, UpdatedAt = Now,
        });
        await _ctx.SaveChangesAsync();
    }

    private async Task AddItemStockAsync(int itemId, decimal currentQty)
    {
        _ctx.ItemStocks.Add(new ItemStock { ItemId = itemId, CurrentQty = currentQty, UpdatedAt = Now });
        await _ctx.SaveChangesAsync();
    }

    /// <summary>
    ///     One Ticket + one TicketItemSum bucket — doubles as both demand history (TotalQuantity)
    ///     and realized-price source (UnitPrice) for AvgRealizedPricesAsync.
    /// </summary>
    private async Task AddSaleAsync(int itemId, decimal quantity, decimal unitPrice, DateTime openedAt)
    {
        int seq = ++_ticketSeq;
        var ticket = new Ticket
        {
            Code = $"T-TEST-{seq:0000}", TableId = _tableId, AreaId = _areaId, CounterId = _counterId,
            ShiftId = _shiftAfternoonId, CashDrawerSessionId = _drawerSessionId, GuestCount = 1,
            Status = TicketStatus.Open, OpenedAt = openedAt, CreatedAt = openedAt, UpdatedAt = openedAt,
        };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();

        var item = await _ctx.Items.AsNoTracking().FirstAsync(i => i.Id == itemId);
        _ctx.TicketItemSums.Add(new TicketItemSum
        {
            TicketId = ticket.Id, ItemId = itemId, ItemCode = item.Code, ItemName = item.Name,
            UomId = _uomId, UomCode = "phan", UomName = "Phan", UnitPrice = unitPrice,
            TotalQuantity = quantity, TotalLineSubtotal = quantity * unitPrice,
            CreatedAt = openedAt, UpdatedAt = openedAt,
        });
        await _ctx.SaveChangesAsync();
    }

    private async Task<long> AddOpenSuggestionAsync(
        string status, decimal orGain, DateTime? expiresAt, params int[] ingredientIds)
    {
        var s = new LockSuggestion
        {
            Status = status, HorizonUntil = Now.AddHours(6), HorizonBasis = "test-seed",
            OrProjectedGain = orGain, CreatedAt = Now.AddHours(-1), ExpiresAt = expiresAt ?? Now.AddHours(6),
        };
        foreach (int ingId in ingredientIds)
            s.Ingredients.Add(new LockSuggestionIngredient
            {
                IngredientId = ingId, UsableQty = 0, RequiredQty = 0, ShortfallQty = 0, CreatedAt = Now,
            });
        _ctx.LockSuggestions.Add(s);
        await _ctx.SaveChangesAsync();
        return s.Id;
    }

    /// <summary>Base scarcity setup: material M with usable=40, dishes D1 (50k) / D2 (100k), each
    /// forecast to 40 units at hour 18 → D1 fully starved, D2 fully served → gain = 1,000,000.</summary>
    private async Task<(int MaterialId, int D1, int D2)> SeedBaseScarcityAsync()
    {
        int material = await AddItemAsync("MAT01", stockable: true, hasRecipe: false, lowStockThreshold: 0m);
        int d1 = await AddItemAsync("D1", stockable: false, hasRecipe: true);
        int d2 = await AddItemAsync("D2", stockable: false, hasRecipe: true);
        await AddBomLineAsync(d1, material, 1m);
        await AddBomLineAsync(d2, material, 1m);
        await AddItemStockAsync(material, 40m);

        DateTime historyAt = Now.AddDays(-5).Date.AddHours(18);
        await AddSaleAsync(d1, 40m, 50_000m, historyAt);
        await AddSaleAsync(d2, 40m, 100_000m, historyAt);

        return (material, d1, d2);
    }

    private static Dictionary<string, string?> DefaultConfig(bool enabled = true) => new()
    {
        [ConfigCodes.AiLockSuggestionEnabled] = enabled ? "true" : "false",
        [ConfigCodes.AiLockSuggestionIntervalMinutes] = "15",
        [ConfigCodes.AiLockSuggestionMinGainAmount] = "100000",
        [ConfigCodes.AiLockSuggestionSupersedePercent] = "25",
        [ConfigCodes.AiLockSuggestionSafetyRatio] = "0.8",
        [ConfigCodes.AiLockSuggestionLastRunAt] = "",
    };

    private RunLockSuggestionPipeline.Handler Handler(
        Dictionary<string, string?> config, ILockSuggestionAdvisor? advisor = null) =>
        new(_ctx, new FakeConfigValueService(config), new FixedClock(Now), advisor ?? new StubAdvisor(_ => null));

    // ── tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Disabled_ReturnsDISABLED()
    {
        var config = DefaultConfig(enabled: false);
        var res = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Outcome.Should().Be("DISABLED");
        res.Value.SuggestionId.Should().BeNull();
    }

    [Fact]
    public async Task Throttled_WithinInterval()
    {
        var config = DefaultConfig();
        config[ConfigCodes.AiLockSuggestionLastRunAt] = Now.AddMinutes(-5).ToString("O");

        var throttled = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);
        throttled.IsSuccess.Should().BeTrue();
        throttled.Value.Outcome.Should().Be("THROTTLED");

        // Force=true bypasses the interval self-gate only; empty DB → proceeds to NO_SCARCITY.
        var forced = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(true), CancellationToken.None);
        forced.Value.Outcome.Should().Be("NO_SCARCITY");
    }

    [Fact]
    public async Task EmptyDatabase_ReturnsNO_SCARCITY()
    {
        var config = DefaultConfig();
        var res = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Outcome.Should().Be("NO_SCARCITY");
    }

    [Fact]
    public async Task Scarcity_CreatesReadySuggestion()
    {
        var (materialId, d1, _) = await SeedBaseScarcityAsync();
        var config = DefaultConfig();
        var advisor = new StubAdvisor(_ => null);

        var res = await Handler(config, advisor).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Outcome.Should().Be("CREATED");
        res.Value.SuggestionId.Should().NotBeNull();

        advisor.LastRequest.Should().NotBeNull();
        advisor.LastRequest!.ProjectedGain.Should().Be(1_000_000m);

        var suggestion = await _ctx.LockSuggestions
            .Include(s => s.Ingredients).Include(s => s.Items)
            .AsNoTracking().FirstAsync(s => s.Id == res.Value.SuggestionId);

        suggestion.Status.Should().Be(LockSuggestionStatus.Ready);
        suggestion.OrProjectedGain.Should().Be(1_000_000m);
        suggestion.Ingredients.Should().ContainSingle(i => i.IngredientId == materialId
            && i.UsableQty == 40m && i.RequiredQty == 80m && i.ShortfallQty == 40m);
        suggestion.Items.Should().ContainSingle(i => i.ItemId == d1
            && i.PrimaryIngredientId == materialId && i.InOrRecommendation);

        // shift-boundary: 15:00 VN is inside Ca Chieu (14–22) → ExpiresAt lands at 22:00 VN
        // the same day, i.e. 15:00 UTC.
        suggestion.ExpiresAt.Should().Be(new DateTime(2026, 8, 3, 15, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public async Task AdvisorNull_ShipsOrPlan()
    {
        await SeedBaseScarcityAsync();
        var config = DefaultConfig();

        var res = await Handler(config, new StubAdvisor(_ => null))
            .Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.Value.Outcome.Should().Be("CREATED");
        var suggestion = await _ctx.LockSuggestions.Include(s => s.Items).AsNoTracking()
            .FirstAsync(s => s.Id == res.Value.SuggestionId);

        suggestion.LlmVerdict.Should().BeNull();
        suggestion.Items.Should().OnlyContain(i => i.InLlmRecommendation == i.InOrRecommendation);
    }

    [Fact]
    public async Task AdvisorRemovesDish_FlagsRecorded()
    {
        // 3 dishes under 1 material: A fully consumes usable stock, B and C both starved
        // (2 lock candidates) — needed to exercise "LLM keeps 1 of 2".
        int material = await AddItemAsync("MAT02", stockable: true, hasRecipe: false, lowStockThreshold: 0m);
        int a = await AddItemAsync("DA", stockable: false, hasRecipe: true);
        int b = await AddItemAsync("DB", stockable: false, hasRecipe: true);
        int c = await AddItemAsync("DC", stockable: false, hasRecipe: true);
        await AddBomLineAsync(a, material, 1m);
        await AddBomLineAsync(b, material, 1m);
        await AddBomLineAsync(c, material, 1m);
        await AddItemStockAsync(material, 20m);

        DateTime historyAt = Now.AddDays(-3).Date.AddHours(18);
        await AddSaleAsync(a, 20m, 300_000m, historyAt);
        await AddSaleAsync(b, 10m, 200_000m, historyAt);
        await AddSaleAsync(c, 10m, 100_000m, historyAt);

        var config = DefaultConfig();
        var advisor = new StubAdvisor(plan => new AdvisorResult(
            LlmVerdict.Modify, KeptItemIds: [b], AddedItemIds: [],
            ItemReasons: new Dictionary<int, string>(), Reasoning: "keep B only",
            ProjectedGain: plan.ProjectedGain, HorizonUntil: null, HorizonBasis: null,
            ConversationId: null, Model: "stub", LatencyMs: 1, TokenCount: 1));

        var res = await Handler(config, advisor).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.Value.Outcome.Should().Be("CREATED");
        var suggestion = await _ctx.LockSuggestions.Include(s => s.Items).AsNoTracking()
            .FirstAsync(s => s.Id == res.Value.SuggestionId);

        suggestion.Items.Should().HaveCount(2);
        suggestion.Items.Should().ContainSingle(i => i.ItemId == b && i.InOrRecommendation && i.InLlmRecommendation);
        suggestion.Items.Should().ContainSingle(i => i.ItemId == c && i.InOrRecommendation && !i.InLlmRecommendation);
    }

    [Fact]
    public async Task AdvisorBelowSafety_SetsFlag()
    {
        await SeedBaseScarcityAsync();
        var config = DefaultConfig();
        var advisor = new StubAdvisor(plan => new AdvisorResult(
            LlmVerdict.Modify, KeptItemIds: [], AddedItemIds: [],
            ItemReasons: new Dictionary<int, string>(), Reasoning: "half the OR gain",
            ProjectedGain: plan.ProjectedGain * 0.5m, HorizonUntil: null, HorizonBasis: null,
            ConversationId: null, Model: "stub", LatencyMs: 1, TokenCount: 1));

        var res = await Handler(config, advisor).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.Value.Outcome.Should().Be("CREATED");
        var suggestion = await _ctx.LockSuggestions.AsNoTracking().FirstAsync(s => s.Id == res.Value.SuggestionId);
        suggestion.IsBelowOrBaseline.Should().BeTrue();
        suggestion.LlmProjectedGain.Should().Be(500_000m);
    }

    [Fact]
    public async Task Dedup_UnchangedGain_ReturnsDEDUPED()
    {
        var (materialId, _, _) = await SeedBaseScarcityAsync();
        await AddOpenSuggestionAsync(LockSuggestionStatus.Ready, orGain: 1_000_000m, expiresAt: null, materialId);

        var config = DefaultConfig();
        var res = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.Value.Outcome.Should().Be("DEDUPED");
        res.Value.SuggestionId.Should().BeNull();
        (await _ctx.LockSuggestions.CountAsync()).Should().Be(1); // no new row created
    }

    [Fact]
    public async Task Supersede_GainJump_ReplacesOld()
    {
        var (materialId, _, _) = await SeedBaseScarcityAsync();
        long oldId = await AddOpenSuggestionAsync(LockSuggestionStatus.Ready, orGain: 100_000m, expiresAt: null, materialId);

        var config = DefaultConfig();
        var res = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.Value.Outcome.Should().Be("CREATED");
        res.Value.SuggestionId.Should().NotBe(oldId);

        var old = await _ctx.LockSuggestions.AsNoTracking().FirstAsync(s => s.Id == oldId);
        old.Status.Should().Be(LockSuggestionStatus.Superseded);
        old.SupersededById.Should().Be(res.Value.SuggestionId);
    }

    [Fact]
    public async Task ExpirySweep_MarksExpired()
    {
        long expiredId = await AddOpenSuggestionAsync(LockSuggestionStatus.Ready, orGain: 1m, expiresAt: Now.AddHours(-1));

        var config = DefaultConfig();
        await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        var row = await _ctx.LockSuggestions.AsNoTracking().FirstAsync(s => s.Id == expiredId);
        row.Status.Should().Be(LockSuggestionStatus.Expired);
    }

    [Fact]
    public async Task BelowGain_ReturnsBELOW_GAIN()
    {
        await SeedBaseScarcityAsync();
        var config = DefaultConfig();
        config[ConfigCodes.AiLockSuggestionMinGainAmount] = "2000000"; // > computed 1,000,000 gain

        var res = await Handler(config).Handle(new RunLockSuggestionPipeline.Command(false), CancellationToken.None);

        res.Value.Outcome.Should().Be("BELOW_GAIN");
        res.Value.SuggestionId.Should().BeNull();
    }

    // ── fakes ─────────────────────────────────────────────────────────────────

    private sealed class FakeConfigValueService(Dictionary<string, string?> values) : IConfigValueService
    {
        public Task<string?> GetAsync(string code, CancellationToken ct = default) =>
            Task.FromResult(values.GetValueOrDefault(code));

        public Task<bool> ExistsAsync(string code, CancellationToken ct = default) =>
            Task.FromResult(values.ContainsKey(code));

        public Task<bool> SetAsync(string code, string? value, int? updatedByStaffAccountId, CancellationToken ct = default)
        {
            values[code] = value;
            return Task.FromResult(true);
        }
    }

    private sealed class FixedClock(DateTime now) : IDateTimeProvider
    {
        public DateTime UtcNow => now;
    }

    private sealed class StubAdvisor(Func<OrRecommendation, AdvisorResult?> respond) : ILockSuggestionAdvisor
    {
        public OrRecommendation? LastRequest { get; private set; }

        public Task<AdvisorResult?> AdviseAsync(OrRecommendation orPlan, CancellationToken ct)
        {
            LastRequest = orPlan;
            return Task.FromResult(respond(orPlan));
        }
    }
}
