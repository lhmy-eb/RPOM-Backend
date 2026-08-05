using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Ai.LockSuggestions.GetLockSuggestionTrace;
using Rpom.Application.Ai.RestaurantContext.GetRestaurantContext;
using Rpom.Application.Ai.RestaurantContext.UpdateRestaurantContext;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

/// <summary>
///     Restaurant context (semantic layer, Task 13): single-logical-row upsert semantics for
///     <see cref="AiRestaurantContext"/>, and the AI call trace for lock-suggestions. Rule most
///     likely to be got wrong: Update must never accumulate rows — the second call updates the
///     same row in place, it does not insert a second active row.
/// </summary>
public sealed class RestaurantContextTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId;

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
    public async Task Get_WhenUnset_ReturnsEmptyContent()
    {
        var result = await new GetRestaurantContext.Handler(_ctx)
            .Handle(new GetRestaurantContext.Query(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Content.Should().BeEmpty();
        result.Value.UpdatedAt.Should().BeNull();
        result.Value.UpdatedByFullName.Should().BeNull();
    }

    [Fact]
    public async Task Update_InsertsThenUpdatesInPlace()
    {
        var first = await UpdateHandler().Handle(
            new UpdateRestaurantContext.Command("Đóng cửa lúc 22h, nhập hàng thứ Hai/Năm."), CancellationToken.None);
        first.IsSuccess.Should().BeTrue();

        var second = await UpdateHandler().Handle(
            new UpdateRestaurantContext.Command("Món tủ: Bò lúc lắc. Cuối tuần đông khách hơn 30%."), CancellationToken.None);
        second.IsSuccess.Should().BeTrue();

        second.Value.Id.Should().Be(first.Value.Id, "the second write must update the same row, not insert a new one");

        var rows = await _ctx.AiRestaurantContexts.Where(c => c.IsActive).ToListAsync();
        rows.Should().ContainSingle("exactly one active row must exist after two updates");
        rows[0].Content.Should().Be("Món tủ: Bò lúc lắc. Cuối tuần đông khách hơn 30%.");
    }

    [Fact]
    public async Task Update_WritesAuditLog()
    {
        await UpdateHandler().Handle(
            new UpdateRestaurantContext.Command("Nội dung test"), CancellationToken.None);

        var logs = await _ctx.AuditLogs.Where(l => l.EntityType == nameof(AiRestaurantContext)).ToListAsync();
        logs.Should().ContainSingle();
        logs[0].Action.Should().Be("CREATE");
        logs[0].ActorStaffAccountId.Should().Be(_staffId);
        logs[0].ActorFullName.Should().NotBeNullOrEmpty();

        await UpdateHandler().Handle(
            new UpdateRestaurantContext.Command("Nội dung test 2"), CancellationToken.None);

        logs = await _ctx.AuditLogs.Where(l => l.EntityType == nameof(AiRestaurantContext)).ToListAsync();
        logs.Should().HaveCount(2);
        logs.Should().Contain(l => l.Action == "UPDATE");
    }

    [Fact]
    public async Task Get_ReturnsLatestContent()
    {
        await UpdateHandler().Handle(new UpdateRestaurantContext.Command("v1"), CancellationToken.None);
        await UpdateHandler().Handle(new UpdateRestaurantContext.Command("v2"), CancellationToken.None);

        var result = await new GetRestaurantContext.Handler(_ctx)
            .Handle(new GetRestaurantContext.Query(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Content.Should().Be("v2");
        result.Value.UpdatedAt.Should().NotBeNull();
        result.Value.UpdatedByFullName.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Trace_WhenNoConversation_ReturnsEmptyMessages()
    {
        long suggestionId = await SeedSuggestionAsync(aiConversationId: null);

        var result = await new GetLockSuggestionTrace.Handler(_ctx)
            .Handle(new GetLockSuggestionTrace.Query(suggestionId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.SuggestionId.Should().Be(suggestionId);
        result.Value.LlmVerdict.Should().BeNull();
        result.Value.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task Trace_NotFound_Fails()
    {
        var result = await new GetLockSuggestionTrace.Handler(_ctx)
            .Handle(new GetLockSuggestionTrace.Query(999_999), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(LockSuggestionErrors.NotFound.Code);
    }

    [Fact]
    public async Task Trace_WithConversation_ReturnsOrderedMessagesAndToolCalls()
    {
        var now = DateTime.UtcNow;
        var conversation = new AiConversation
        {
            OwnerStaffId = null,
            Title = "Lock suggestion — test",
            Status = "ACTIVE",
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        _ctx.AiConversations.Add(conversation);
        await _ctx.SaveChangesAsync();

        var msg2 = new AiMessage
        {
            ConversationId = conversation.Id, Role = "ASSISTANT", Content = "Verdict",
            SequenceNumber = 2, CreatedAt = now,
        };
        var msg1 = new AiMessage
        {
            ConversationId = conversation.Id, Role = "SYSTEM", Content = "Prompt",
            SequenceNumber = 1, CreatedAt = now,
        };
        _ctx.AiMessages.AddRange(msg2, msg1);
        await _ctx.SaveChangesAsync();

        _ctx.AiToolCallLogs.Add(new AiToolCallLog
        {
            MessageId = msg2.Id, ToolName = "getStockLevel", InputJson = "{}", OutputJson = "{\"ok\":true}",
            Status = "SUCCESS", CreatedAt = now,
        });
        await _ctx.SaveChangesAsync();

        long suggestionId = await SeedSuggestionAsync(conversation.Id);

        var result = await new GetLockSuggestionTrace.Handler(_ctx)
            .Handle(new GetLockSuggestionTrace.Query(suggestionId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Messages.Should().HaveCount(2);
        result.Value.Messages[0].SequenceNumber.Should().Be(1);
        result.Value.Messages[0].Role.Should().Be("SYSTEM");
        result.Value.Messages[1].SequenceNumber.Should().Be(2);
        result.Value.Messages[1].ToolCalls.Should().ContainSingle(t => t.ToolName == "getStockLevel");
    }

    // ---------- helpers ----------

    private UpdateRestaurantContext.Handler UpdateHandler() => new(_ctx, Staff(), Clock());

    private async Task<long> SeedSuggestionAsync(long? aiConversationId)
    {
        var now = DateTime.UtcNow;
        var suggestion = new LockSuggestion
        {
            Status = LockSuggestionStatus.Ready,
            HorizonUntil = now.AddHours(4),
            HorizonBasis = "Test horizon",
            OrProjectedGain = 500_000m,
            AiConversationId = aiConversationId,
            CreatedAt = now,
            ExpiresAt = now.AddHours(4),
        };
        _ctx.LockSuggestions.Add(suggestion);
        await _ctx.SaveChangesAsync();
        return suggestion.Id;
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "OWNER", Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "o", PasswordHash = "x", FullName = "Chủ quán", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(role, staff);
        await _ctx.SaveChangesAsync();
        _staffId = staff.Id;
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }
}
