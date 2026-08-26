using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Pgvector.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Ai.AnalysisPrompts;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Msg = Rpom.Infrastructure.Ai.Chat.AzureChatCompletionClient.ChatMessage;

namespace Rpom.Infrastructure.Ai.Chat;

internal sealed class AgentService(
    AzureChatCompletionClient client, IDbContext db, IDateTimeProvider clock,
    AssistantToolDispatcher dispatcher, ILogger<AgentService> logger)
    : IAgentService
{
    private const int MaxRounds = 6;
    private const string UnavailableNarrative =
        "Xin lỗi, trợ lý AI hiện chưa phản hồi được (chưa cấu hình hoặc yêu cầu bị từ chối). "
        + "Vui lòng thử lại hoặc diễn đạt câu hỏi khác.";
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly ReportAnalysisContextNormalizer ReportContextNormalizer = new();
    private static readonly ReportAnalysisPromptComposer ReportPromptComposer = new();
    private static readonly Error ReportContextRequiresNewConversation = Error.BadRequest(
        "ReportAnalysisContext.RequiresNewConversation",
        "Report analysis must start a new conversation.");
    private static readonly Error InvalidStoredReportSnapshot = Error.Failure(
        "AiConversation.ReportSnapshotInvalid",
        "The saved report analysis context is unavailable.");

    public async Task<AgentTurnResult> RunAsync(
        int ownerStaffId,
        IReadOnlySet<string> effectivePermissions,
        long? conversationId,
        string userMessage,
        ReportAnalysisContext? reportContext,
        CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        long? ownedConversationId = await ResolveOwnedConversationIdAsync(
            ownerStaffId,
            conversationId,
            ct);
        if (reportContext is not null && ownedConversationId is not null)
        {
            throw new AgentRequestException(ReportContextRequiresNewConversation);
        }
        ReportAnalysisPromptSnapshot? reportSnapshot;
        string? reportSnapshotJson = null;
        if (reportContext is not null)
        {
            reportSnapshot = await CreateReportSnapshotAsync(reportContext, ct);
            reportSnapshotJson = JsonSerializer.Serialize(reportSnapshot, WebJson);
        }
        else
        {
            reportSnapshot = await LoadReportSnapshotAsync(ownedConversationId, ct);
        }
        bool isReportMode = reportSnapshot is not null;
        bool replaysStoredReport = reportContext is null && reportSnapshot is not null;

        // System prompt carries today's date so the model resolves relative dates itself.
        string corePrompt = AssistantTools.BuildSystemPrompt(now);
        string systemPrompt = reportSnapshot is null
            ? corePrompt
            : ReportPromptComposer.ComposeSystemPrompt(
                corePrompt,
                reportSnapshot.ReportType,
                reportSnapshot.GlobalPromptContent,
                reportSnapshot.ReportPromptContent);
        var messages = new List<Msg>
        {
            new() { Role = "system", Content = systemPrompt },
        };

        // Replay prior turns of THIS conversation (current session only) so follow-up questions
        // have context. Only USER/ASSISTANT text is persisted (tool traffic is not), so the replay
        // is a clean alternating transcript. Bound it to the most recent turns, retaining the
        // model-only report seed when the data-bearing first turn is older than that window.
        if (ownedConversationId is long existingConversationId)
        {
            var history = await db.AiMessages
                .AsNoTracking()
                .Where(m => m.ConversationId == existingConversationId
                    && (m.Role == AiMessageRole.User || m.Role == AiMessageRole.Assistant))
                .OrderBy(m => m.SequenceNumber)
                .Select(m => new { m.Role, m.Content, m.SequenceNumber, m.ReportContextJson })
                .ToListAsync(ct);

            var replay = history.TakeLast(20).ToList();
            if (replaysStoredReport)
            {
                var reportSeed = history.FirstOrDefault(message => message.ReportContextJson != null);
                if (reportSeed is not null && replay.All(message => message.SequenceNumber != reportSeed.SequenceNumber))
                {
                    replay.Insert(0, reportSeed);
                }
            }

            bool reportDataReplayed = false;
            foreach (var h in replay)
            {
                bool includeReportData = !reportDataReplayed
                    && replaysStoredReport
                    && h.ReportContextJson is not null;
                messages.Add(new Msg
                {
                    Role = h.Role == AiMessageRole.User ? "user" : "assistant",
                    Content = includeReportData
                        ? ModelFacingReportMessage(h.Content, reportSnapshot!)
                        : h.Content,
                });
                reportDataReplayed |= includeReportData;
            }
        }

        string modelUserMessage = reportContext is not null && reportSnapshot is not null
            ? ModelFacingReportMessage(userMessage, reportSnapshot)
            : userMessage;
        messages.Add(new Msg { Role = "user", Content = modelUserMessage });

        var toolResults = new Dictionary<string, JsonElement>(); // resultId → data
        var visualizations = new List<AiVisualization>();
        var toolRounds = new List<PendingToolRound>();
        string narrative = "";
        int rid = 0;
        int totalTokens = 0; // accumulated across all round trips of this turn
        for (int round = 0; round < MaxRounds; round++)
        {
            ChatCompletion? completion = await client.CompleteAsync(
                messages,
                isReportMode ? null : AssistantTools.Defs,
                ct);
            if (completion is null)
            {
                narrative = UnavailableNarrative;
                break;
            }

            totalTokens += completion.TotalTokens;

            var calls = completion.Message.ToolCalls;
            if (!isReportMode && completion.FinishReason == "tool_calls" && calls is { Count: > 0 })
            {
                messages.Add(new Msg { Role = "assistant", Content = completion.Message.Content, ToolCalls = calls });

                string toolMessageContent = JsonSerializer.Serialize(
                    calls.Select(call => new { call.Function.Name, call.Function.Arguments }));
                DateTime toolMessageCreatedAt = clock.UtcNow;
                var toolLogs = new List<PendingToolLog>();

                foreach (var call in calls)
                {
                    var callSw = Stopwatch.StartNew();
                    AssistantToolExecution execution;
                    try
                    {
                        execution = await dispatcher.DispatchAsync(
                            call.Function.Name,
                            call.Function.Arguments,
                            effectivePermissions,
                            toolResults,
                            visualizations,
                            rid,
                            ct);
                        rid = execution.NextResultId;
                    }
                    catch (OperationCanceledException)
                    {
                        throw; // genuine cancellation must propagate, not be reported to the model
                    }
                    catch (Exception ex)
                    {
                        // One failing tool must not kill the whole turn: log the real error and hand the
                        // model a generic failure note so it can respond gracefully or try another path.
                        logger.LogError(ex, "AI tool {Tool} failed", call.Function.Name);
                        var payload = AssistantToolPayload.ToolExecutionFailed(
                            "tool.execution_failed",
                            "Không lấy được dữ liệu từ công cụ này. Hãy nói rõ với người dùng nếu không thể trả lời.");
                        execution = new AssistantToolExecution(
                            payload.Json,
                            AiToolCallStatus.Error,
                            AssistantToolDispatcher.BoundErrorMessage(ex.Message),
                            rid);
                    }
                    callSw.Stop();

                    toolLogs.Add(new PendingToolLog(
                        call.Function.Name,
                        NormalizeToolCallAuditInput(call.Function.Arguments),
                        execution.OutputJson,
                        execution.Status,
                        AssistantToolDispatcher.BoundErrorMessage(execution.ErrorMessage),
                        (int)callSw.ElapsedMilliseconds,
                        clock.UtcNow));

                    messages.Add(new Msg { Role = "tool", ToolCallId = call.Id, Content = execution.OutputJson });
                }
                toolRounds.Add(new PendingToolRound(
                    toolMessageContent,
                    toolMessageCreatedAt,
                    toolLogs));
                continue;
            }

            narrative = completion.Message.Content ?? "";
            break;
        }

        long persistedConversationId = await FinalizeTurnAsync(
            Guid.NewGuid(),
            ownerStaffId,
            ownedConversationId,
            userMessage,
            reportSnapshotJson,
            now,
            toolRounds,
            narrative,
            visualizations,
            totalTokens,
            ct);

        return new AgentTurnResult(persistedConversationId, narrative, visualizations);
    }

    private async Task<ReportAnalysisPromptSnapshot> CreateReportSnapshotAsync(
        ReportAnalysisContext context,
        CancellationToken ct)
    {
        var normalized = ReportContextNormalizer.Normalize(context);
        if (normalized.IsFailure)
        {
            throw new AgentRequestException(normalized.Error);
        }

        string reportScopeKey = AiAnalysisPromptCatalog.ScopeKey(
            AiAnalysisPromptCatalog.ReportScope,
            context.ReportType);
        var activePrompts = await db.AiAnalysisPromptVersions
            .AsNoTracking()
            .Where(x => x.IsActive
                && (x.ScopeKey == AiAnalysisPromptCatalog.GlobalScope || x.ScopeKey == reportScopeKey))
            .Select(x => new { x.Id, x.ScopeKey, x.Content })
            .ToListAsync(ct);
        var global = activePrompts.SingleOrDefault(x => x.ScopeKey == AiAnalysisPromptCatalog.GlobalScope);
        var report = activePrompts.SingleOrDefault(x => x.ScopeKey == reportScopeKey);
        using JsonDocument normalizedContext = JsonDocument.Parse(normalized.Value.Json);

        return new ReportAnalysisPromptSnapshot(
            context.ReportType,
            normalizedContext.RootElement.Clone(),
            normalized.Value.IsTruncated,
            normalized.Value.TotalItems,
            normalized.Value.IncludedItems,
            global?.Id,
            global?.Content ?? string.Empty,
            report?.Id,
            report?.Content ?? string.Empty);
    }

    private async Task<ReportAnalysisPromptSnapshot?> LoadReportSnapshotAsync(
        long? conversationId,
        CancellationToken ct)
    {
        if (conversationId is null)
        {
            return null;
        }

        string? json = await db.AiMessages
            .AsNoTracking()
            .Where(message => message.ConversationId == conversationId
                && message.Role == AiMessageRole.User
                && message.ReportContextJson != null)
            .OrderBy(message => message.SequenceNumber)
            .Select(message => message.ReportContextJson)
            .FirstOrDefaultAsync(ct);
        if (json is null)
        {
            return null;
        }

        try
        {
            ReportAnalysisPromptSnapshot? snapshot =
                JsonSerializer.Deserialize<ReportAnalysisPromptSnapshot>(json, WebJson);
            if (snapshot is not null
                && IsValidReportSnapshot(snapshot)
                && await HasValidPromptProvenanceAsync(snapshot, ct))
            {
                return snapshot;
            }
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            logger.LogWarning(
                exception,
                "Stored report context snapshot for AI conversation {ConversationId} is invalid",
                conversationId);
            throw new AgentRequestException(InvalidStoredReportSnapshot);
        }

        logger.LogWarning(
            "Stored report context snapshot for AI conversation {ConversationId} is invalid",
            conversationId);
        throw new AgentRequestException(InvalidStoredReportSnapshot);
    }

    private async Task<bool> HasValidPromptProvenanceAsync(
        ReportAnalysisPromptSnapshot snapshot,
        CancellationToken ct)
    {
        long[] referencedIds = new[]
            {
                snapshot.GlobalPromptVersionId,
                snapshot.ReportPromptVersionId,
            }
            .OfType<long>()
            .Distinct()
            .ToArray();
        if (referencedIds.Length == 0)
        {
            return true;
        }

        var versions = await db.AiAnalysisPromptVersions
            .AsNoTracking()
            .Where(version => referencedIds.Contains(version.Id))
            .Select(version => new
            {
                version.Id,
                version.ScopeKey,
                version.Scope,
                version.ReportType,
                version.Content,
            })
            .ToListAsync(ct);

        bool globalMatches = snapshot.GlobalPromptVersionId is null
            || versions.Any(version =>
                version.Id == snapshot.GlobalPromptVersionId
                && version.ScopeKey == AiAnalysisPromptCatalog.GlobalScope
                && version.Scope == AiAnalysisPromptCatalog.GlobalScope
                && version.ReportType == null
                && version.Content == snapshot.GlobalPromptContent);
        string reportScopeKey = AiAnalysisPromptCatalog.ScopeKey(
            AiAnalysisPromptCatalog.ReportScope,
            snapshot.ReportType);
        bool reportMatches = snapshot.ReportPromptVersionId is null
            || versions.Any(version =>
                version.Id == snapshot.ReportPromptVersionId
                && version.ScopeKey == reportScopeKey
                && version.Scope == AiAnalysisPromptCatalog.ReportScope
                && version.ReportType == snapshot.ReportType
                && version.Content == snapshot.ReportPromptContent);
        return globalMatches && reportMatches;
    }

    private static bool IsValidReportSnapshot(ReportAnalysisPromptSnapshot snapshot)
    {
        if (!AiAnalysisPromptCatalog.IsValidReportType(snapshot.ReportType)
            || snapshot.GlobalPromptContent is null
            || snapshot.ReportPromptContent is null
            || snapshot.GlobalPromptContent.Length > 4_000
            || snapshot.ReportPromptContent.Length > 4_000
            || snapshot.GlobalPromptVersionId is <= 0
            || snapshot.ReportPromptVersionId is <= 0
            || (snapshot.GlobalPromptVersionId is null && snapshot.GlobalPromptContent.Length != 0)
            || (snapshot.ReportPromptVersionId is null && snapshot.ReportPromptContent.Length != 0)
            || snapshot.TotalItems < 0
            || snapshot.IncludedItems < 0
            || snapshot.IncludedItems > snapshot.TotalItems
            || (!snapshot.IsTruncated && snapshot.IncludedItems != snapshot.TotalItems)
            || (snapshot.IsTruncated && snapshot.IncludedItems >= snapshot.TotalItems)
            || snapshot.NormalizedContext.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        JsonElement context = snapshot.NormalizedContext;
        if (!context.TryGetProperty("reportType", out JsonElement reportType)
            || reportType.ValueKind != JsonValueKind.String
            || reportType.GetString() != snapshot.ReportType
            || !context.TryGetProperty("filters", out JsonElement filters)
            || filters.ValueKind != JsonValueKind.Object
            || !context.TryGetProperty("selectedItemId", out JsonElement selectedItemId)
            || !IsNullableInt32(selectedItemId)
            || !context.TryGetProperty("data", out JsonElement data)
            || data.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)
            || !context.TryGetProperty("isTruncated", out JsonElement isTruncated)
            || isTruncated.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || isTruncated.GetBoolean() != snapshot.IsTruncated
            || !context.TryGetProperty("totalItems", out JsonElement totalItems)
            || !totalItems.TryGetInt32(out int total)
            || total != snapshot.TotalItems
            || !context.TryGetProperty("includedItems", out JsonElement includedItems)
            || !includedItems.TryGetInt32(out int included)
            || included != snapshot.IncludedItems
            || !ReportAnalysisContextNormalizer.IsWithinDepthLimit(filters)
            || !ReportAnalysisContextNormalizer.IsWithinDepthLimit(data)
            || !ReportAnalysisContextNormalizer.IsWithinModelContextBudget(context)
            || ReportAnalysisContextNormalizer.CountRepresentedItems(data) != snapshot.IncludedItems)
        {
            return false;
        }

        return true;
    }

    private static bool IsNullableInt32(JsonElement element) =>
        element.ValueKind == JsonValueKind.Null
        || (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out _));

    private static string ModelFacingReportMessage(
        string displayContent,
        ReportAnalysisPromptSnapshot snapshot) =>
        ReportPromptComposer.ComposeUserMessage(
            displayContent,
            ReportAnalysisContextNormalizer.SerializeNormalizedEnvelope(snapshot.NormalizedContext),
            snapshot.IsTruncated,
            snapshot.IncludedItems,
            snapshot.TotalItems);

    /// <summary>Cosine-nearest RESTAURANT_KNOWLEDGE chunks for a query embedding. Public + static so
    /// it can be unit-tested against a Testcontainers pgvector DB without the LLM in the loop.</summary>
    public static async Task<IReadOnlyList<(string SourceRef, string ChunkText)>> RetrieveKnowledgeAsync(
        IDbContext db, float[] queryVector, int topK, CancellationToken ct)
    {
        var vec = new Pgvector.Vector(queryVector);
        var rows = await db.RagDocumentChunks
            .Where(c => c.IsActive
                && c.SourceType == RagSourceType.RestaurantKnowledge
                && c.Embedding != null)
            .OrderBy(c => c.Embedding!.CosineDistance(vec))
            .Take(topK)
            .Select(c => new { c.SourceRef, c.ChunkText })
            .ToListAsync(ct);
        return rows.Select(r => (r.SourceRef, r.ChunkText)).ToList();
    }

    /// <summary>Resolve each visualization's dataRef against cached tool results and inject rows.</summary>
    public static IReadOnlyList<AiVisualization> BuildVisualizations(
        JsonElement args, IReadOnlyDictionary<string, JsonElement> toolResults)
    {
        var list = new List<AiVisualization>();
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("visualizations", out var vizArr)
            || vizArr.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (var v in vizArr.EnumerateArray())
        {
            string kind = GetStr(v, "kind") ?? "chart";
            string title = GetStr(v, "title") ?? "";
            string? chartType = GetStr(v, "chartType");
            string? xField = GetStr(v, "xField");

            var series = v.TryGetProperty("series", out var s) && s.ValueKind == JsonValueKind.Array
                ? s.EnumerateArray().Select(e => new AiSeries(GetStr(e, "name") ?? "", GetStr(e, "field") ?? "")).ToList()
                : null;

            var columns = v.TryGetProperty("columns", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(e => new AiColumn(GetStr(e, "field") ?? "", GetStr(e, "header") ?? "", GetStr(e, "format"))).ToList()
                : null;

            var metrics = v.TryGetProperty("metrics", out var m) && m.ValueKind == JsonValueKind.Array
                ? m.EnumerateArray().Select(e => new AiMetric(GetStr(e, "label") ?? "", GetStr(e, "value") ?? "", GetStr(e, "unit"))).ToList()
                : null;

            var data = ResolveDataRef(GetStr(v, "dataRef"), toolResults)
                ?? (v.TryGetProperty("inlineData", out var inl) && inl.ValueKind == JsonValueKind.Array ? RowsFrom(inl) : null);

            list.Add(new AiVisualization(kind, title, chartType, xField,
                series is null ? null : (IReadOnlyList<AiSeries>)series,
                columns is null ? null : (IReadOnlyList<AiColumn>)columns,
                metrics is null ? null : (IReadOnlyList<AiMetric>)metrics,
                data));
        }
        return list;
    }

    private static IReadOnlyList<Dictionary<string, object?>> RowsFrom(JsonElement arr) =>
        arr.EnumerateArray().Select(row =>
            row.EnumerateObject().ToDictionary(
                p => p.Name,
                p => (object?)(p.Value.ValueKind == JsonValueKind.Number ? p.Value.GetDecimal() : p.Value.ToString())))
            .ToList();

    private static IReadOnlyList<Dictionary<string, object?>>? ResolveDataRef(
        string? dataRef, IReadOnlyDictionary<string, JsonElement> toolResults)
    {
        if (string.IsNullOrWhiteSpace(dataRef))
        {
            return null;
        }

        string[] parts = dataRef.Split('.');
        if (!toolResults.TryGetValue(parts[0], out JsonElement node))
        {
            return null;
        }

        JsonElement root = node;
        JsonElement truncatedElement = default;
        bool isOperationalEnvelope = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("rows", out _)
            && root.TryGetProperty("isTruncated", out truncatedElement);
        bool targetsRows = parts.Skip(1).Any(part => string.Equals(part, "rows", StringComparison.Ordinal));

        // An operational envelope must name a concrete array; never let the legacy fallback
        // silently descend into its only top-level array (usually bounded rows).
        if (isOperationalEnvelope && parts.Length == 1)
        {
            return null;
        }

        foreach (string seg in parts.Skip(1))
        {
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(seg, out var child))
            {
                node = child;
            }
            else if (!isOperationalEnvelope && seg == "data")
            {
                continue; // envelope wrapper the model hallucinated; ignore
            }
            else
            {
                return null;
            }
        }

        if (isOperationalEnvelope)
        {
            if (targetsRows && truncatedElement.ValueKind == JsonValueKind.True)
            {
                return null;
            }
            // Explicit full paths may end only in a top-level array. A breakdown container
            // remains ambiguous even when it currently has a single array property.
            if (node.ValueKind != JsonValueKind.Array || !IsFlatObjectArray(node))
            {
                return null;
            }

            return RowsFrom(node);
        }

        // Legacy pre-envelope payloads retain the forgiving single-array fallback.
        if (node.ValueKind == JsonValueKind.Object)
        {
            var arrays = node.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array).ToList();
            if (arrays.Count == 1)
            {
                node = arrays[0].Value;
            }
        }
        if (node.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return RowsFrom(node);
    }

    private static bool IsFlatObjectArray(JsonElement array) => array.EnumerateArray().All(row =>
        row.ValueKind == JsonValueKind.Object
        && row.EnumerateObject().All(property => property.Value.ValueKind is JsonValueKind.String
            or JsonValueKind.Number
            or JsonValueKind.True
            or JsonValueKind.False
            or JsonValueKind.Null));

    /// <summary>
    /// Produces JSON accepted by the <c>jsonb</c> audit column without changing the arguments sent
    /// to the dispatcher. Valid model JSON is retained; invalid values are captured in a bounded
    /// diagnostic wrapper so an audit-write failure can never abort the chat turn.
    /// </summary>
    internal static string NormalizeToolCallAuditInput(string? rawArguments)
    {
        if (string.IsNullOrWhiteSpace(rawArguments))
        {
            return "{}";
        }

        try
        {
            using JsonDocument _ = JsonDocument.Parse(rawArguments);
            return rawArguments;
        }
        catch (JsonException)
        {
            const int maxRawCharacters = 2_048;
            string boundedRaw = rawArguments.Length <= maxRawCharacters
                ? rawArguments
                : rawArguments[..maxRawCharacters];
            return JsonSerializer.Serialize(new { rawArguments = boundedRaw });
        }
    }

    private async Task<long?> ResolveOwnedConversationIdAsync(
        int ownerStaffId,
        long? id,
        CancellationToken ct)
    {
        if (id is null)
        {
            return null;
        }

        return await db.AiConversations
            .AsNoTracking()
            .Where(conversation => conversation.Id == id && conversation.OwnerStaffId == ownerStaffId)
            .Select(conversation => (long?)conversation.Id)
            .SingleOrDefaultAsync(ct);
    }

    private async Task<long> FinalizeTurnAsync(
        Guid turnId,
        int ownerStaffId,
        long? preferredConversationId,
        string userMessage,
        string? reportSnapshotJson,
        DateTime userCreatedAt,
        IReadOnlyList<PendingToolRound> toolRounds,
        string narrative,
        IReadOnlyList<AiVisualization> visualizations,
        int totalTokens,
        CancellationToken ct)
    {
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        bool firstAttempt = true;
        return await strategy.ExecuteAsync(async () =>
        {
            if (!firstAttempt)
            {
                db.ChangeTracker.Clear();
            }
            firstAttempt = false;
            await using IDbContextTransaction transaction =
                await db.Database.BeginTransactionAsync(ct);

            long? alreadyFinalizedConversationId = await db.AiMessages
                .AsNoTracking()
                .Where(message => message.TurnId == turnId
                    && message.Role == AiMessageRole.User
                    && message.Conversation.OwnerStaffId == ownerStaffId)
                .Select(message => (long?)message.ConversationId)
                .SingleOrDefaultAsync(ct);
            if (alreadyFinalizedConversationId is not null)
            {
                await transaction.CommitAsync(ct);
                return alreadyFinalizedConversationId.Value;
            }

            AiConversation? conversation = null;
            if (preferredConversationId is long existingId)
            {
                conversation = await db.AiConversations
                    .FromSqlInterpolated(
                        $"SELECT * FROM public.ai_conversations WHERE id = {existingId} AND owner_staff_id = {ownerStaffId} FOR UPDATE")
                    .SingleOrDefaultAsync(ct);
            }

            if (conversation is null)
            {
                conversation = new AiConversation
                {
                    OwnerStaffId = ownerStaffId,
                    Status = AiConversationStatus.Active,
                    StartedAt = userCreatedAt,
                    CreatedAt = userCreatedAt,
                    UpdatedAt = userCreatedAt,
                    MessageCount = 0,
                };
                db.AiConversations.Add(conversation);
            }

            conversation.Title ??= userMessage.Length <= 60
                ? userMessage
                : userMessage[..60] + "…";
            int sequence = conversation.MessageCount;
            AiMessage userDbMessage = NewMessage(
                conversation,
                AiMessageRole.User,
                userMessage,
                ++sequence,
                userCreatedAt);
            userDbMessage.TurnId = turnId;
            userDbMessage.ReportContextJson = reportSnapshotJson;
            db.AiMessages.Add(userDbMessage);

            foreach (PendingToolRound round in toolRounds)
            {
                AiMessage toolMessage = NewMessage(
                    conversation,
                    AiMessageRole.ToolCall,
                    round.Content,
                    ++sequence,
                    round.CreatedAt);
                db.AiMessages.Add(toolMessage);
                foreach (PendingToolLog log in round.Logs)
                {
                    db.AiToolCallLogs.Add(new AiToolCallLog
                    {
                        Message = toolMessage,
                        ToolName = log.ToolName,
                        InputJson = log.InputJson,
                        OutputJson = log.OutputJson,
                        Status = log.Status,
                        ErrorMessage = log.ErrorMessage,
                        LatencyMs = log.LatencyMs,
                        CreatedAt = log.CreatedAt,
                    });
                }
            }

            var assistantMessage = NewMessage(
                conversation,
                AiMessageRole.Assistant,
                narrative,
                ++sequence,
                clock.UtcNow);
            assistantMessage.VisualizationsJson = visualizations.Count > 0
                ? JsonSerializer.Serialize(visualizations)
                : null;
            assistantMessage.TokenCount = totalTokens > 0 ? totalTokens : null;
            db.AiMessages.Add(assistantMessage);
            conversation.MessageCount = sequence;
            conversation.UpdatedAt = clock.UtcNow;

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return conversation.Id;
        });
    }

    private static AiMessage NewMessage(AiConversation convo, string role, string content, int seq, DateTime now) =>
        new() { Conversation = convo, Role = role, Content = content, SequenceNumber = seq, CreatedAt = now };

    private sealed record PendingToolRound(
        string Content,
        DateTime CreatedAt,
        IReadOnlyList<PendingToolLog> Logs);

    private sealed record PendingToolLog(
        string ToolName,
        string InputJson,
        string? OutputJson,
        string Status,
        string? ErrorMessage,
        int LatencyMs,
        DateTime CreatedAt);

    private static string? GetStr(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString() : null;
}
