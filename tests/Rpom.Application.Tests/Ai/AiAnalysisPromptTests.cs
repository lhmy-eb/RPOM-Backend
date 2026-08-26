using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Npgsql;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Access;
using Rpom.Application.Ai.AnalysisPrompts;
using Rpom.Application.Ai.AnalysisPrompts.GetSettings;
using Rpom.Application.Ai.AnalysisPrompts.ListHistory;
using Rpom.Application.Ai.AnalysisPrompts.RestorePrompt;
using Rpom.Application.Ai.AnalysisPrompts.SavePrompt;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

public sealed class AiAnalysisPromptTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _database =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private ApplicationDbContext _db = null!;
    private Dictionary<string, int> _staffIds = null!;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _database.GetConnectionString(),
                o => o.EnableRetryOnFailure()
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _db = new ApplicationDbContext(_options);
        await _db.Database.MigrateAsync();

        DateTime now = DateTime.UtcNow;
        var roles = new[]
        {
            new Role { Code = Roles.Owner, Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new Role { Code = Roles.AdminVendor, Name = "Admin", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
            new Role { Code = Roles.Manager, Name = "Manager", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now },
        };
        _db.Roles.AddRange(roles);
        await _db.SaveChangesAsync();

        var accounts = new[]
        {
            Account("owner", "Owner", roles[0], now),
            Account("admin", "Admin", roles[1], now),
            Account("manager", "Manager", roles[2], now),
        };
        _db.StaffAccounts.AddRange(accounts);
        await _db.SaveChangesAsync();
        _staffIds = accounts.ToDictionary(x => x.Username, x => x.Id);
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task Settings_SaveClearAndRestore_CreateAppendOnlyVersions()
    {
        var store = Store(_db);
        var settings = new GetSettings.Handler(_db, Staff("owner"));
        var save = new SavePrompt.Handler(_db, Staff("owner"), store);
        var restore = new RestorePrompt.Handler(_db, Staff("owner"), store);
        CancellationToken ct = CancellationToken.None;

        var initial = await settings.Handle(new GetSettings.Query(), ct);
        initial.Value.Global.Should().BeNull();
        initial.Value.ReportTypes.Select(x => new { x.Code, x.Label }).Should().Equal(
            new { Code = "REVENUE_SUMMARY", Label = "Báo cáo doanh thu tổng thể" },
            new { Code = "REVENUE", Label = "Doanh thu" },
            new { Code = "TICKET_LIST", Label = "Danh sách phiếu" },
            new { Code = "ITEM_SALES", Label = "Bán hàng" },
            new { Code = "CATEGORY", Label = "Danh mục" },
            new { Code = "ITEM", Label = "Món hàng" },
            new { Code = "TOP_ORDER_STAFF_BY_ITEM", Label = "Top nhân viên theo món" },
            new { Code = "TOP_SELLERS", Label = "Top bán chạy" },
            new { Code = "SHIFT", Label = "Ca làm việc" },
            new { Code = "INGREDIENT", Label = "Nguyên liệu" },
            new { Code = "STOCK_ALERT", Label = "Tồn kho" });
        initial.Value.ReportTypes.Should().OnlyContain(x => x.Active == null);

        var first = await save.Handle(new SavePrompt.Command("GLOBAL", null, "Ưu tiên rủi ro vận hành"), ct);
        var cleared = await save.Handle(new SavePrompt.Command("GLOBAL", null, ""), ct);
        cleared.Value.VersionNumber.Should().Be(first.Value.VersionNumber + 1);
        cleared.Value.Content.Should().BeEmpty();

        var restored = await restore.Handle(new RestorePrompt.Command(first.Value.Id), ct);
        restored.Value.Content.Should().Be("Ưu tiên rủi ro vận hành");
        restored.Value.RestoredFromId.Should().Be(first.Value.Id);
        restored.Value.VersionNumber.Should().Be(cleared.Value.VersionNumber + 1);

        var rows = await _db.AiAnalysisPromptVersions.OrderBy(x => x.VersionNumber).ToListAsync(ct);
        rows.Should().HaveCount(3);
        rows.Should().ContainSingle(x => x.IsActive && x.Id == restored.Value.Id);

        var history = await new ListHistory.Handler(_db, Staff("owner"))
            .Handle(new ListHistory.Query("GLOBAL", null, 20, null), ct);
        history.Value.Items.Select(x => x.VersionNumber).Should().Equal(3, 2, 1);
        history.Value.Items.Should().OnlyContain(x => x.CreatedByFullName == "Owner");
        history.Value.NextBeforeVersionNumber.Should().BeNull();
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("admin")]
    public async Task OwnerAndAdminVendor_CanReadAndSave(string username)
    {
        var currentStaff = Staff(username);
        var store = Store(_db);
        var settings = await new GetSettings.Handler(_db, currentStaff)
            .Handle(new GetSettings.Query(), CancellationToken.None);
        var saved = await new SavePrompt.Handler(_db, currentStaff, store)
            .Handle(new SavePrompt.Command("GLOBAL", null, username), CancellationToken.None);

        settings.IsSuccess.Should().BeTrue();
        saved.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Manager_IsUnauthorizedForEveryPromptHandler()
    {
        var currentStaff = Staff("manager");
        var store = Store(_db);

        var settings = await new GetSettings.Handler(_db, currentStaff)
            .Handle(new GetSettings.Query(), CancellationToken.None);
        var save = await new SavePrompt.Handler(_db, currentStaff, store)
            .Handle(new SavePrompt.Command("GLOBAL", null, "blocked"), CancellationToken.None);
        var history = await new ListHistory.Handler(_db, currentStaff)
            .Handle(new ListHistory.Query("GLOBAL", null, 20, null), CancellationToken.None);
        var restore = await new RestorePrompt.Handler(_db, currentStaff, store)
            .Handle(new RestorePrompt.Command(123), CancellationToken.None);

        new[] { settings.Error.Type, save.Error.Type, history.Error.Type, restore.Error.Type }
            .Should().OnlyContain(x => x == ErrorType.UnAuthorized);
    }

    [Fact]
    public async Task History_UsesBoundedStableCursorPagesNewestFirst()
    {
        var store = Store(_db);
        string scopeKey = AiAnalysisPromptCatalog.ScopeKey("GLOBAL", null);
        for (int version = 1; version <= 5; version++)
        {
            await store.AppendAsync(
                scopeKey,
                "GLOBAL",
                null,
                $"version-{version}",
                _staffIds["owner"],
                null,
                CancellationToken.None);
        }

        var handler = new ListHistory.Handler(_db, Staff("owner"));
        var first = await handler.Handle(
            new ListHistory.Query("GLOBAL", null, 2, null),
            CancellationToken.None);
        first.Value.Items.Select(item => item.VersionNumber).Should().Equal(5, 4);
        first.Value.NextBeforeVersionNumber.Should().Be(4);

        await store.AppendAsync(
            scopeKey,
            "GLOBAL",
            null,
            "version-6",
            _staffIds["owner"],
            null,
            CancellationToken.None);

        var second = await handler.Handle(
            new ListHistory.Query("GLOBAL", null, 2, first.Value.NextBeforeVersionNumber),
            CancellationToken.None);
        second.Value.Items.Select(item => item.VersionNumber).Should().Equal(3, 2);
        second.Value.NextBeforeVersionNumber.Should().Be(2);

        var last = await handler.Handle(
            new ListHistory.Query("GLOBAL", null, 2, second.Value.NextBeforeVersionNumber),
            CancellationToken.None);
        last.Value.Items.Select(item => item.VersionNumber).Should().Equal(1);
        last.Value.NextBeforeVersionNumber.Should().BeNull();
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(51, null)]
    [InlineData(20, 0)]
    public async Task History_RejectsOutOfRangePageArguments(int pageSize, int? beforeVersionNumber)
    {
        var result = await new ListHistory.Handler(_db, Staff("owner")).Handle(
            new ListHistory.Query("GLOBAL", null, pageSize, beforeVersionNumber),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("AiAnalysisPrompt.InvalidHistoryPage");
        result.Error.Type.Should().Be(ErrorType.Validation);
    }

    [Theory]
    [InlineData("GLOBAL:WRONG", "GLOBAL", null, 1)]
    [InlineData("REPORT:REVENUE", "REPORT", null, 1)]
    [InlineData("REPORT:REVENUE", "REPORT", "REVENUE", 0)]
    public async Task Database_RejectsInvalidPromptScopeShapeAndNonPositiveVersion(
        string scopeKey,
        string scope,
        string? reportType,
        int versionNumber)
    {
        Func<Task> act = () => _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.ai_analysis_prompt_versions
                (scope_key, scope, report_type, content, version_number, is_active,
                 created_by_staff_id, created_at)
            VALUES
                ({scopeKey}, {scope}, {reportType}, 'invalid', {versionNumber}, false,
                 {_staffIds["owner"]}, {DateTime.UtcNow})
            """);

        NpgsqlException exception = (await act.Should().ThrowAsync<NpgsqlException>()).Which;
        exception.Should().BeOfType<PostgresException>();
        ((PostgresException)exception).SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
    }

    [Fact]
    public void Model_ContainsPromptScopeShapeAndPositiveVersionCheckConstraints()
    {
        var entity = _db.GetService<IDesignTimeModel>().Model
            .FindEntityType(typeof(Rpom.Domain.Ai.AiAnalysisPromptVersion));

        entity.Should().NotBeNull();
        string?[] constraintNames = entity!.GetCheckConstraints()
            .Select(constraint => constraint.Name)
            .ToArray();
        constraintNames.Should().Contain("ck_ai_analysis_prompt_scope_shape");
        constraintNames.Should().Contain("ck_ai_analysis_prompt_version_positive");
    }

    [Fact]
    public void SavePromptValidator_RejectsUnknownReportTypeAndContentOver4000Characters()
    {
        var validator = new SavePrompt.Validator();

        validator.Validate(new SavePrompt.Command("REPORT", "UNKNOWN", "prompt")).IsValid.Should().BeFalse();
        validator.Validate(new SavePrompt.Command("REPORT", "REVENUE", new string('x', 4001))).IsValid.Should().BeFalse();
        validator.Validate(new SavePrompt.Command("REPORT", null, "prompt")).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task SaveAndRestore_ThroughProductionCommandPipeline_JoinTheOuterTransaction()
    {
        await using ServiceProvider provider = BuildProductionPipelineProvider("owner");
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        ISender sender = scope.ServiceProvider.GetRequiredService<ISender>();

        var saved = await sender.Send(new SavePrompt.Command("GLOBAL", null, "first"));
        var restored = await sender.Send(new RestorePrompt.Command(saved.Value.Id));

        saved.IsSuccess.Should().BeTrue();
        restored.IsSuccess.Should().BeTrue();
        restored.Value.RestoredFromId.Should().Be(saved.Value.Id);
        restored.Value.VersionNumber.Should().Be(2);
    }

    [Fact]
    public async Task ConcurrentAppends_KeepOneActiveVersionAndUniqueVersionNumbers()
    {
        await using var firstDb = new ApplicationDbContext(_options);
        await using var secondDb = new ApplicationDbContext(_options);
        var firstStore = Store(firstDb);
        var secondStore = Store(secondDb);
        string scopeKey = AiAnalysisPromptCatalog.ScopeKey("GLOBAL", null);

        await Task.WhenAll(
            firstStore.AppendAsync(scopeKey, "GLOBAL", null, "first", _staffIds["owner"], null, CancellationToken.None),
            secondStore.AppendAsync(scopeKey, "GLOBAL", null, "second", _staffIds["admin"], null, CancellationToken.None));

        await using var verificationDb = new ApplicationDbContext(_options);
        var rows = await verificationDb.AiAnalysisPromptVersions
            .Where(x => x.ScopeKey == scopeKey)
            .ToListAsync();
        rows.Count(x => x.IsActive).Should().Be(1);
        rows.Select(x => x.VersionNumber).Should().OnlyHaveUniqueItems();
    }

    private AiAnalysisPromptStore Store(ApplicationDbContext db) => new(db, Clock());

    private ICurrentStaff Staff(string username)
    {
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(_staffIds[username]);
        return staff;
    }

    private static IDateTimeProvider Clock()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_ => DateTime.UtcNow);
        return clock;
    }

    private static StaffAccount Account(string username, string fullName, Role role, DateTime now) => new()
    {
        Username = username,
        FullName = fullName,
        PasswordHash = "hash",
        RoleId = role.Id,
        IsActive = true,
        IsLocked = false,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private ServiceProvider BuildProductionPipelineProvider(string username)
    {
        var currentStaff = Staff(username);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<ApplicationDbContext>((_, options) => options
            .UseNpgsql(
                _database.GetConnectionString(),
                o => o.EnableRetryOnFailure()
                    .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                    .UseVector())
            .UseSnakeCaseNamingConvention());
        services.AddScoped<Rpom.Application.Abstraction.Data.IDbContext>(
            provider => provider.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<ICurrentStaff>(_ => currentStaff);
        services.AddSingleton(Clock());
        services.AddScoped<IAiAnalysisPromptStore, AiAnalysisPromptStore>();
        services.AddApplication(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }
}
