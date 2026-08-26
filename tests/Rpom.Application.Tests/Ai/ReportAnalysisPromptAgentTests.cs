using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Npgsql;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Behaviors;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Ai.Conversations.GetConversation;
using Rpom.Application.Ai.Chat;
using Rpom.Application.Configuration;
using Rpom.Domain.Access;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Ai;

public sealed class ReportAnalysisPromptAgentTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private readonly PostgreSqlContainer _database = new PostgreSqlBuilder()
        .WithImage("pgvector/pgvector:pg17")
        .Build();
    private ApplicationDbContext _db = null!;
    private readonly DateTime _now = new(2026, 8, 26, 8, 0, 0, DateTimeKind.Utc);
    private int _ownerId;

    public async Task InitializeAsync()
    {
        await _database.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_database.GetConnectionString(), npgsql => npgsql
                .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                .UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _db = new ApplicationDbContext(options);
        await _db.Database.MigrateAsync();
        _ownerId = await SeedOwnerAsync();
    }

    public async Task DisposeAsync()
    {
        await _db.DisposeAsync();
        await _database.DisposeAsync();
    }

    [Fact]
    public async Task RunAsync_SelectsToolsOnlyForManualConversationMode()
    {
        var recorder = new RecordingHandler();
        AgentService agent = CreateAgent(recorder);

        await agent.RunAsync(_ownerId, new HashSet<string>(), null, "Hỏi thủ công", null, CancellationToken.None);
        await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Phân tích báo cáo",
            ReportContext(),
            CancellationToken.None);

        using JsonDocument manualRequest = JsonDocument.Parse(recorder.Requests[0]);
        using JsonDocument reportRequest = JsonDocument.Parse(recorder.Requests[1]);
        manualRequest.RootElement.GetProperty("tools").GetArrayLength().Should().BeGreaterThan(0);
        reportRequest.RootElement.TryGetProperty("tools", out _).Should().BeFalse();
        reportRequest.RootElement.TryGetProperty("tool_choice", out _).Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_InvalidIncomingReportContextReturnsStableValidationWithoutCallingAzure()
    {
        var recorder = new RecordingHandler();
        AgentService agent = CreateAgent(recorder);
        var invalidContext = new ReportAnalysisContext(
            "UNKNOWN",
            JsonSerializer.SerializeToElement(new { }),
            null,
            JsonSerializer.SerializeToElement(Array.Empty<object>()));

        Func<Task> act = async () => await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Phân tích báo cáo",
            invalidContext,
            CancellationToken.None);

        AgentRequestException exception = (await act.Should().ThrowAsync<AgentRequestException>()).Which;
        exception.Error.Code.Should().Be("ReportAnalysisContext.Invalid");
        exception.Error.Description.Should().Be("Report analysis context is invalid.");
        exception.Error.Type.Should().Be(ErrorType.Validation);
        recorder.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_NewReportConversationPersistsSnapshotButProjectsOnlyDisplayContent()
    {
        (AiAnalysisPromptVersion global, AiAnalysisPromptVersion report) = await SeedActivePromptsAsync(
            "GLOBAL_MARKER",
            "REPORT_MARKER");
        var recorder = new RecordingHandler();
        AgentTurnResult result = await CreateAgent(recorder).RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Phân tích top nhân viên",
            ReportContext(),
            CancellationToken.None);

        AiConversation conversation = await _db.AiConversations
            .AsNoTracking()
            .SingleAsync(x => x.Id == result.ConversationId);
        AiMessage savedUser = await _db.AiMessages
            .AsNoTracking()
            .SingleAsync(x => x.ConversationId == result.ConversationId && x.Role == AiMessageRole.User);
        conversation.Title.Should().Be("Phân tích top nhân viên");
        conversation.Title.Should().NotContain("reportType");
        savedUser.Content.Should().Be("Phân tích top nhân viên");
        savedUser.ReportContextJson.Should().NotBeNull();
        (await _db.AiMessages.AsNoTracking()
                .Where(x => x.ConversationId == result.ConversationId)
                .Select(x => x.Role)
                .ToListAsync())
            .Should().NotContain(AiMessageRole.System);

        using JsonDocument snapshot = JsonDocument.Parse(savedUser.ReportContextJson!);
        JsonElement snapshotRoot = snapshot.RootElement;
        snapshotRoot.GetProperty("reportType").GetString().Should().Be("TOP_ORDER_STAFF_BY_ITEM");
        snapshotRoot.GetProperty("globalPromptVersionId").GetInt64().Should().Be(global.Id);
        snapshotRoot.GetProperty("reportPromptVersionId").GetInt64().Should().Be(report.Id);
        snapshotRoot.GetProperty("globalPromptContent").GetString().Should().Be("GLOBAL_MARKER");
        snapshotRoot.GetProperty("reportPromptContent").GetString().Should().Be("REPORT_MARKER");
        snapshotRoot.GetProperty("normalizedContext").GetProperty("data")[0]
            .GetProperty("itemName").GetString().Should().Be("Phở bò");

        using JsonDocument request = JsonDocument.Parse(recorder.Requests.Single());
        JsonElement messages = request.RootElement.GetProperty("messages");
        string systemText = messages[0].GetProperty("content").GetString()!;
        string modelUserText = messages[1].GetProperty("content").GetString()!;
        systemText.IndexOf("SERVER_OWNED_REPORT_PROFILE", StringComparison.Ordinal).Should()
            .BeLessThan(systemText.IndexOf("GLOBAL_MARKER", StringComparison.Ordinal));
        systemText.IndexOf("GLOBAL_MARKER", StringComparison.Ordinal).Should()
            .BeLessThan(systemText.IndexOf("REPORT_MARKER", StringComparison.Ordinal));
        modelUserText.Should().Contain("Phân tích top nhân viên");
        modelUserText.Should().Contain("\"reportType\":\"TOP_ORDER_STAFF_BY_ITEM\"");
        using JsonDocument modelContext = ParseModelContext(modelUserText);
        modelContext.RootElement.GetProperty("data")[0].GetProperty("itemName").GetString()
            .Should().Be("Phở bò");

        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(_ownerId);
        var projected = await new GetConversation.Handler(_db, currentStaff)
            .Handle(new GetConversation.Query(result.ConversationId), CancellationToken.None);
        projected.Value.Title.Should().Be("Phân tích top nhân viên");
        projected.Value.Turns.Single(x => x.Role == AiMessageRole.User).Content
            .Should().Be("Phân tích top nhân viên");
        JsonSerializer.Serialize(projected.Value).Should().NotContain("reportContext");
        JsonSerializer.Serialize(projected.Value).Should().NotContain("Phở bò");
    }

    [Fact]
    public async Task RunAsync_InvalidStoredSnapshotsFailClosedWithoutCallingAzureOrEnablingTools()
    {
        string[] invalidSnapshots =
        [
            "null",
            "{}",
            """{"reportType":"UNKNOWN","normalizedContext":{},"isTruncated":false,"totalItems":0,"includedItems":0,"globalPromptVersionId":null,"globalPromptContent":"","reportPromptVersionId":null,"reportPromptContent":""}""",
            """{"reportType":"TOP_ORDER_STAFF_BY_ITEM","normalizedContext":{"reportType":"TOP_ORDER_STAFF_BY_ITEM"},"isTruncated":false,"totalItems":0,"includedItems":0,"globalPromptVersionId":null,"globalPromptContent":"","reportPromptVersionId":null,"reportPromptContent":""}""",
        ];
        var recorder = new RecordingHandler();
        AgentService agent = CreateAgent(recorder);

        foreach (string invalidSnapshot in invalidSnapshots)
        {
            var conversation = new AiConversation
            {
                OwnerStaffId = _ownerId,
                Title = "Report",
                Status = AiConversationStatus.Active,
                StartedAt = _now,
                CreatedAt = _now,
                UpdatedAt = _now,
                MessageCount = 1,
            };
            _db.AiMessages.Add(new AiMessage
            {
                Conversation = conversation,
                Role = AiMessageRole.User,
                Content = "Phân tích báo cáo",
                ReportContextJson = invalidSnapshot,
                SequenceNumber = 1,
                CreatedAt = _now,
            });
            await _db.SaveChangesAsync();

            Func<Task> act = async () => await agent.RunAsync(
                _ownerId,
                new HashSet<string>(),
                conversation.Id,
                "Hỏi tiếp",
                null,
                CancellationToken.None);

            AgentRequestException exception = (await act.Should().ThrowAsync<AgentRequestException>()).Which;
            exception.Error.Code.Should().Be("AiConversation.ReportSnapshotInvalid");
            exception.Error.Type.Should().Be(ErrorType.Failure);
        }

        recorder.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotRejectsDataThatDoesNotRepresentIncludedItemCount()
    {
        string snapshot = SnapshotJson(
            JsonSerializer.SerializeToElement(new[] { new { itemId = 42 } }),
            isTruncated: false,
            totalItems: 0,
            includedItems: 0);

        await AssertStoredSnapshotRejectedAsync(snapshot);
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotRejectsObjectWhoseRecursiveItemCountDoesNotMatchMetadata()
    {
        string snapshot = SnapshotJson(
            JsonSerializer.SerializeToElement(new
            {
                groups = new[]
                {
                    new { staff = new[] { new { id = 42 } } },
                },
            }),
            isTruncated: false,
            totalItems: 1,
            includedItems: 1);

        await AssertStoredSnapshotRejectedAsync(snapshot);
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotRejectsNormalizedEnvelopeOverModelBudget()
    {
        string snapshot = SnapshotJson(
            JsonSerializer.SerializeToElement(new { summary = new string('x', 24_000) }),
            isTruncated: false,
            totalItems: 0,
            includedItems: 0);

        await AssertStoredSnapshotRejectedAsync(snapshot);
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotAtExactModelBudgetSurvivesDatabaseRoundTrip()
    {
        string snapshot = SnapshotJsonWithCanonicalEnvelopeLength(24_000);
        (AgentService agent, long conversationId, RecordingHandler recorder) =
            await PrepareStoredSnapshotAsync(snapshot);

        await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            conversationId,
            "Hỏi tiếp",
            null,
            CancellationToken.None);

        recorder.Requests.Should().ContainSingle();
        using JsonDocument request = JsonDocument.Parse(recorder.Requests[0]);
        string reportMessage = request.RootElement.GetProperty("messages")
            .EnumerateArray()
            .Select(message => message.GetProperty("content").GetString()!)
            .Single(content => content.Contains("REPORT_DATA", StringComparison.Ordinal));
        using JsonDocument modelContext = ParseModelContext(reportMessage);
        modelContext.RootElement.GetRawText().Length.Should().Be(24_000);
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotOneCharacterOverModelBudgetIsRejected()
    {
        string snapshot = SnapshotJsonWithCanonicalEnvelopeLength(24_001);

        await AssertStoredSnapshotRejectedAsync(snapshot);
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotRejectsDataBeyondMaximumNestingDepth()
    {
        string nestedJson = "0";
        for (int depth = 0; depth < 13; depth++)
        {
            nestedJson = $$"""{"level":{{nestedJson}}}""";
        }

        using JsonDocument nested = JsonDocument.Parse(nestedJson);
        string snapshot = SnapshotJson(
            nested.RootElement,
            isTruncated: false,
            totalItems: 0,
            includedItems: 0);

        await AssertStoredSnapshotRejectedAsync(snapshot);
    }

    [Fact]
    public async Task RunAsync_UnavailableAzureStillPersistsVisibleReportTurnAndSnapshot()
    {
        var recorder = new RecordingHandler();
        AgentTurnResult result = await CreateAgent(recorder, azureConfigured: false).RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Phân tích top nhân viên",
            ReportContext(),
            CancellationToken.None);

        result.ConversationId.Should().BeGreaterThan(0);
        result.Narrative.Should().Contain("chưa phản hồi được");
        recorder.Requests.Should().BeEmpty();
        AiConversation conversation = await _db.AiConversations
            .AsNoTracking()
            .SingleAsync(x => x.Id == result.ConversationId);
        conversation.Title.Should().Be("Phân tích top nhân viên");
        conversation.MessageCount.Should().Be(2);
        List<AiMessage> messages = await _db.AiMessages
            .AsNoTracking()
            .Where(x => x.ConversationId == result.ConversationId)
            .OrderBy(x => x.SequenceNumber)
            .ToListAsync();
        messages.Select(x => x.Role).Should().Equal(AiMessageRole.User, AiMessageRole.Assistant);
        messages[0].Content.Should().Be("Phân tích top nhân viên");
        messages[0].ReportContextJson.Should().NotBeNull();
        messages[1].Content.Should().Be(result.Narrative);
    }

    [Fact]
    public async Task SendChatMessagePipeline_CallsProviderWithoutAnAmbientDatabaseTransaction()
    {
        var observer = new TransactionObservingHandler(
            () => _db.Database.CurrentTransaction is not null);
        AgentService agent = CreateAgent(observer);
        var currentStaff = Substitute.For<ICurrentStaff>();
        currentStaff.StaffAccountId.Returns(_ownerId);
        currentStaff.GetPermissions().Returns([]);
        var command = new SendChatMessage.Command(null, "Hỏi thủ công", null);
        var handler = new SendChatMessage.Handler(agent, currentStaff);
        var pipeline = new TransactionPipelineBehavior<
            SendChatMessage.Command,
            Result<SendChatMessage.Response>>(_db);

        Result<SendChatMessage.Response> result = await pipeline.Handle(
            command,
            () => handler.Handle(command, CancellationToken.None),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        observer.SawTransaction.Should().BeFalse();
    }

    [Fact]
    public async Task RunAsync_TransientFinalizationRetriesWithoutCallingProviderTwiceOrDuplicatingTurn()
    {
        var interceptor = new TransientFinalizationInterceptor();
        var retryOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_database.GetConnectionString(), npgsql => npgsql
                .EnableRetryOnFailure(maxRetryCount: 2)
                .MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default)
                .UseVector())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(interceptor)
            .Options;
        await using var retryDb = new ApplicationDbContext(retryOptions);
        var recorder = new RecordingHandler();
        AgentService agent = CreateAgent(recorder, context: retryDb);
        interceptor.Arm();

        AgentTurnResult result = await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Hỏi thủ công",
            null,
            CancellationToken.None);

        interceptor.FailuresThrown.Should().Be(1);
        recorder.Requests.Should().ContainSingle("the provider result must be reused across DB retry attempts");
        List<AiMessage> messages = await retryDb.AiMessages
            .AsNoTracking()
            .Where(message => message.ConversationId == result.ConversationId)
            .OrderBy(message => message.SequenceNumber)
            .ToListAsync();
        messages.Select(message => message.Role)
            .Should().Equal(AiMessageRole.User, AiMessageRole.Assistant);
        messages.Single(message => message.Role == AiMessageRole.User).TurnId.Should().NotBeNull();
    }

    [Fact]
    public async Task RunAsync_HttpTransportFailurePersistsUserAndFallbackAssistant()
    {
        await AssertProviderFailurePersistsFallbackAsync(new ThrowingHandler(
            _ => new HttpRequestException("network unavailable")));
    }

    [Fact]
    public async Task RunAsync_MalformedSuccessJsonPersistsUserAndFallbackAssistant()
    {
        await AssertProviderFailurePersistsFallbackAsync(new StaticResponseHandler("{not-json"));
    }

    [Fact]
    public async Task RunAsync_ProviderTimeoutPersistsUserAndFallbackAssistant()
    {
        await AssertProviderFailurePersistsFallbackAsync(new ThrowingHandler(
            _ => new TaskCanceledException("provider timeout", new TimeoutException())));
    }

    [Fact]
    public async Task RunAsync_CallerCancellationPropagatesWithoutPersistingAPartialTurn()
    {
        int conversationsBefore = await _db.AiConversations.CountAsync();
        int messagesBefore = await _db.AiMessages.CountAsync();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        AgentService agent = CreateAgent(new ThrowingHandler(
            token => new OperationCanceledException(token)));

        Func<Task> act = () => agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Hỏi thủ công",
            null,
            cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await _db.AiConversations.CountAsync()).Should().Be(conversationsBefore);
        (await _db.AiMessages.CountAsync()).Should().Be(messagesBefore);
    }

    [Fact]
    public async Task RunAsync_StoredSnapshotRejectsMissingWrongScopeOrChangedPromptProvenance()
    {
        AiAnalysisPromptVersion global = Prompt("GLOBAL", null, "ORIGINAL_GLOBAL", 1);
        AiAnalysisPromptVersion report = Prompt(
            "REPORT",
            "TOP_ORDER_STAFF_BY_ITEM",
            "ORIGINAL_REPORT",
            1);
        _db.AiAnalysisPromptVersions.AddRange(global, report);
        await _db.SaveChangesAsync();

        string[] invalidSnapshots =
        [
            SnapshotJsonWithPromptProvenance(global.Id + 10_000, "ORIGINAL_GLOBAL", report.Id, "ORIGINAL_REPORT"),
            SnapshotJsonWithPromptProvenance(report.Id, "ORIGINAL_REPORT", report.Id, "ORIGINAL_REPORT"),
            SnapshotJsonWithPromptProvenance(global.Id, "CHANGED_GLOBAL", report.Id, "ORIGINAL_REPORT"),
        ];

        foreach (string snapshot in invalidSnapshots)
        {
            await AssertStoredSnapshotRejectedAsync(snapshot);
        }
    }

    [Fact]
    public async Task RunAsync_ReportConversationRejectsReplacementContextAndReplaysOriginalSnapshotBeyondHistoryCap()
    {
        (AiAnalysisPromptVersion oldGlobal, AiAnalysisPromptVersion oldReport) = await SeedActivePromptsAsync(
            "OLD_GLOBAL_MARKER",
            "OLD_REPORT_MARKER");
        var recorder = new RecordingHandler();
        AgentService agent = CreateAgent(recorder);
        AgentTurnResult first = await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Phân tích top nhân viên",
            ReportContext(),
            CancellationToken.None);

        AiConversation conversation = await _db.AiConversations.SingleAsync(x => x.Id == first.ConversationId);
        for (int sequence = 3; sequence <= 24; sequence++)
        {
            _db.AiMessages.Add(new AiMessage
            {
                ConversationId = conversation.Id,
                Role = sequence % 2 == 1 ? AiMessageRole.User : AiMessageRole.Assistant,
                Content = $"history-{sequence}",
                SequenceNumber = sequence,
                CreatedAt = _now,
            });
        }
        conversation.MessageCount = 24;
        oldGlobal.IsActive = false;
        oldReport.IsActive = false;
        _db.AiAnalysisPromptVersions.AddRange(
            Prompt("GLOBAL", null, "NEW_GLOBAL_MARKER", 2),
            Prompt("REPORT", "TOP_ORDER_STAFF_BY_ITEM", "NEW_REPORT_MARKER", 2));
        await _db.SaveChangesAsync();

        Func<Task> replacement = async () => await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            conversation.Id,
            "Thay dữ liệu báo cáo",
            ReportContext(),
            CancellationToken.None);
        AgentRequestException replacementError =
            (await replacement.Should().ThrowAsync<AgentRequestException>()).Which;
        replacementError.Error.Code.Should().Be("ReportAnalysisContext.RequiresNewConversation");
        replacementError.Error.Type.Should().Be(ErrorType.Validation);
        recorder.Requests.Should().ContainSingle();

        await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            conversation.Id,
            "Món nào cần chú ý thêm?",
            null,
            CancellationToken.None);

        using JsonDocument followUpRequest = JsonDocument.Parse(recorder.Requests[1]);
        JsonElement root = followUpRequest.RootElement;
        root.TryGetProperty("tools", out _).Should().BeFalse();
        string systemText = root.GetProperty("messages")[0].GetProperty("content").GetString()!;
        systemText.Should().Contain("OLD_GLOBAL_MARKER");
        systemText.Should().Contain("OLD_REPORT_MARKER");
        systemText.Should().NotContain("NEW_GLOBAL_MARKER");
        systemText.Should().NotContain("NEW_REPORT_MARKER");
        string allModelMessages = string.Join(
            "\n",
            root.GetProperty("messages")
                .EnumerateArray()
                .Select(message => message.GetProperty("content").GetString()));
        allModelMessages.Should().Contain("Phân tích top nhân viên");
        allModelMessages.Should().Contain("Món nào cần chú ý thêm?");
        string replayedReportMessage = root.GetProperty("messages")
            .EnumerateArray()
            .Select(message => message.GetProperty("content").GetString()!)
            .Single(content => content.Contains("REPORT_DATA", StringComparison.Ordinal));
        using JsonDocument replayedContext = ParseModelContext(replayedReportMessage);
        replayedContext.RootElement.GetProperty("data")[0].GetProperty("itemName").GetString()
            .Should().Be("Phở bò");

        List<AiMessage> savedUsers = await _db.AiMessages
            .AsNoTracking()
            .Where(x => x.ConversationId == conversation.Id && x.Role == AiMessageRole.User)
            .OrderBy(x => x.SequenceNumber)
            .ToListAsync();
        savedUsers[0].ReportContextJson.Should().NotBeNull();
        savedUsers.Skip(1).Should().OnlyContain(x => x.ReportContextJson == null);
    }

    private AgentService CreateAgent(
        HttpMessageHandler handler,
        bool azureConfigured = true,
        ApplicationDbContext? context = null)
    {
        var values = new Dictionary<string, string?>();
        if (azureConfigured)
        {
            values[ConfigCodes.AzureOpenAiEndpoint] = "https://ai.example.test";
            values[ConfigCodes.AzureOpenAiApiKey] = "test-key";
            values[ConfigCodes.AzureOpenAiDeployment] = "test-deployment";
        }
        var client = new AzureChatCompletionClient(
            new HttpClient(handler),
            new FakeConfig(values),
            NullLogger<AzureChatCompletionClient>.Instance);
        ApplicationDbContext agentDb = context ?? _db;
        var dispatcher = new AssistantToolDispatcher(
            Substitute.For<ISender>(),
            Substitute.For<IEmbeddingService>(),
            agentDb);
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(_now);
        return new AgentService(client, agentDb, clock, dispatcher, NullLogger<AgentService>.Instance);
    }

    private async Task<int> SeedOwnerAsync()
    {
        var role = new Role
        {
            Code = "OWNER_TEST",
            Name = "Owner",
            IsSystemRole = true,
            CreatedAt = _now,
            UpdatedAt = _now,
        };
        var owner = new StaffAccount
        {
            Username = "report-owner",
            FullName = "Report Owner",
            PasswordHash = "hash",
            Role = role,
            IsActive = true,
            CreatedAt = _now,
            UpdatedAt = _now,
        };
        _db.Add(owner);
        await _db.SaveChangesAsync();
        return owner.Id;
    }

    private async Task<(AiAnalysisPromptVersion Global, AiAnalysisPromptVersion Report)> SeedActivePromptsAsync(
        string globalContent,
        string reportContent)
    {
        AiAnalysisPromptVersion global = Prompt("GLOBAL", null, globalContent, 1);
        AiAnalysisPromptVersion report = Prompt("REPORT", "TOP_ORDER_STAFF_BY_ITEM", reportContent, 1);
        _db.AiAnalysisPromptVersions.AddRange(global, report);
        await _db.SaveChangesAsync();
        return (global, report);
    }

    private AiAnalysisPromptVersion Prompt(string scope, string? reportType, string content, int version) => new()
    {
        ScopeKey = reportType is null ? scope : $"{scope}:{reportType}",
        Scope = scope,
        ReportType = reportType,
        Content = content,
        VersionNumber = version,
        IsActive = true,
        CreatedByStaffId = _ownerId,
        CreatedAt = _now,
    };

    private static ReportAnalysisContext ReportContext() => new(
        "TOP_ORDER_STAFF_BY_ITEM",
        JsonSerializer.SerializeToElement(new { fromDate = "2026-08-01", toDate = "2026-08-26" }),
        42,
        JsonSerializer.SerializeToElement(new[]
        {
            new
            {
                itemId = 42,
                itemName = "Phở bò",
                totalQuantity = 6,
                topStaff = new[] { new { staffName = "An", quantity = 6, percentageOfItemQuantity = 100 } },
            },
        }));

    private async Task AssertStoredSnapshotRejectedAsync(string snapshot)
    {
        (AgentService agent, long conversationId, RecordingHandler recorder) =
            await PrepareStoredSnapshotAsync(snapshot);

        Func<Task> act = async () => await agent.RunAsync(
            _ownerId,
            new HashSet<string>(),
            conversationId,
            "Hỏi tiếp",
            null,
            CancellationToken.None);

        AgentRequestException exception = (await act.Should().ThrowAsync<AgentRequestException>()).Which;
        exception.Error.Code.Should().Be("AiConversation.ReportSnapshotInvalid");
        exception.Error.Type.Should().Be(ErrorType.Failure);
        recorder.Requests.Should().BeEmpty();
    }

    private async Task<(AgentService Agent, long ConversationId, RecordingHandler Recorder)>
        PrepareStoredSnapshotAsync(string snapshot)
    {
        var conversation = new AiConversation
        {
            OwnerStaffId = _ownerId,
            Title = "Report",
            Status = AiConversationStatus.Active,
            StartedAt = _now,
            CreatedAt = _now,
            UpdatedAt = _now,
            MessageCount = 1,
        };
        _db.AiMessages.Add(new AiMessage
        {
            Conversation = conversation,
            Role = AiMessageRole.User,
            Content = "Phân tích báo cáo",
            ReportContextJson = snapshot,
            SequenceNumber = 1,
            CreatedAt = _now,
        });
        await _db.SaveChangesAsync();
        var recorder = new RecordingHandler();

        return (CreateAgent(recorder), conversation.Id, recorder);
    }

    private static string SnapshotJson(
        JsonElement data,
        bool isTruncated,
        int totalItems,
        int includedItems) =>
        JsonSerializer.Serialize(new
        {
            ReportType = "TOP_ORDER_STAFF_BY_ITEM",
            NormalizedContext = new
            {
                ReportType = "TOP_ORDER_STAFF_BY_ITEM",
                Filters = new { },
                SelectedItemId = (int?)null,
                IsTruncated = isTruncated,
                TotalItems = totalItems,
                IncludedItems = includedItems,
                Data = data,
            },
            IsTruncated = isTruncated,
            TotalItems = totalItems,
            IncludedItems = includedItems,
            GlobalPromptVersionId = (long?)null,
            GlobalPromptContent = "",
            ReportPromptVersionId = (long?)null,
            ReportPromptContent = "",
        }, WebJson);

    private static string SnapshotJsonWithCanonicalEnvelopeLength(int targetLength)
    {
        string baselineSnapshot = SnapshotJson(
            JsonSerializer.SerializeToElement(new { summary = "" }, WebJson),
            isTruncated: false,
            totalItems: 0,
            includedItems: 0);
        using JsonDocument baseline = JsonDocument.Parse(baselineSnapshot);
        int baselineLength = JsonSerializer.Serialize(
            baseline.RootElement.GetProperty("normalizedContext"),
            WebJson).Length;
        int fillerLength = targetLength - baselineLength;
        fillerLength.Should().BeGreaterThanOrEqualTo(0);

        string snapshot = SnapshotJson(
            JsonSerializer.SerializeToElement(new { summary = new string('x', fillerLength) }, WebJson),
            isTruncated: false,
            totalItems: 0,
            includedItems: 0);
        using JsonDocument exact = JsonDocument.Parse(snapshot);
        JsonSerializer.Serialize(exact.RootElement.GetProperty("normalizedContext"), WebJson)
            .Length.Should().Be(targetLength);
        return snapshot;
    }

    private static string SnapshotJsonWithPromptProvenance(
        long? globalPromptVersionId,
        string globalPromptContent,
        long? reportPromptVersionId,
        string reportPromptContent) =>
        JsonSerializer.Serialize(new
        {
            ReportType = "TOP_ORDER_STAFF_BY_ITEM",
            NormalizedContext = new
            {
                ReportType = "TOP_ORDER_STAFF_BY_ITEM",
                Filters = new { },
                SelectedItemId = (int?)null,
                IsTruncated = false,
                TotalItems = 0,
                IncludedItems = 0,
                Data = Array.Empty<object>(),
            },
            IsTruncated = false,
            TotalItems = 0,
            IncludedItems = 0,
            GlobalPromptVersionId = globalPromptVersionId,
            GlobalPromptContent = globalPromptContent,
            ReportPromptVersionId = reportPromptVersionId,
            ReportPromptContent = reportPromptContent,
        }, WebJson);

    private async Task AssertProviderFailurePersistsFallbackAsync(HttpMessageHandler providerHandler)
    {
        int conversationsBefore = await _db.AiConversations.CountAsync();
        AgentTurnResult result = await CreateAgent(providerHandler).RunAsync(
            _ownerId,
            new HashSet<string>(),
            null,
            "Hỏi thủ công",
            null,
            CancellationToken.None);

        result.Narrative.Should().Contain("chưa phản hồi được");
        (await _db.AiConversations.CountAsync()).Should().Be(conversationsBefore + 1);
        List<AiMessage> messages = await _db.AiMessages
            .AsNoTracking()
            .Where(message => message.ConversationId == result.ConversationId)
            .OrderBy(message => message.SequenceNumber)
            .ToListAsync();
        messages.Select(message => message.Role)
            .Should().Equal(AiMessageRole.User, AiMessageRole.Assistant);
        messages[0].Content.Should().Be("Hỏi thủ công");
        messages[1].Content.Should().Be(result.Narrative);
    }

    private static JsonDocument ParseModelContext(string modelMessage)
    {
        int jsonStart = modelMessage.IndexOf('{');
        jsonStart.Should().BeGreaterThanOrEqualTo(0);
        return JsonDocument.Parse(modelMessage[jsonStart..]);
    }

    private sealed class FakeConfig(Dictionary<string, string?> values) : IConfigValueService
    {
        public Task<string?> GetAsync(string code, CancellationToken ct = default) =>
            Task.FromResult(values.GetValueOrDefault(code));

        public Task<bool> ExistsAsync(string code, CancellationToken ct = default) =>
            Task.FromResult(values.ContainsKey(code));

        public Task<bool> SetAsync(
            string code,
            string? value,
            int? updatedByStaffAccountId,
            CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"role":"assistant","content":"safe reply"},"finish_reason":"stop"}],"usage":{"total_tokens":1}}""",
                    Encoding.UTF8,
                    "application/json"),
            };
        }
    }

    private sealed class StaticResponseHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
    }

    private sealed class ThrowingHandler(Func<CancellationToken, Exception> exceptionFactory)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(exceptionFactory(cancellationToken));
    }

    private sealed class TransactionObservingHandler(Func<bool> hasTransaction) : HttpMessageHandler
    {
        public bool SawTransaction { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            SawTransaction = hasTransaction();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """{"choices":[{"message":{"role":"assistant","content":"safe reply"},"finish_reason":"stop"}],"usage":{"total_tokens":1}}""",
                    Encoding.UTF8,
                    "application/json"),
            });
        }
    }

    private sealed class TransientFinalizationInterceptor : SaveChangesInterceptor
    {
        private int _failNext;

        public int FailuresThrown { get; private set; }

        public void Arm() => _failNext = 1;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _failNext, 0) == 1)
            {
                FailuresThrown++;
                throw new NpgsqlException("transient finalization failure", new TimeoutException());
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
