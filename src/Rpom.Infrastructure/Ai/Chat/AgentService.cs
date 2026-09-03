using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pgvector.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Common;
using Rpom.Domain.Ai;
using Msg = Rpom.Infrastructure.Ai.Chat.AzureChatCompletionClient.ChatMessage;

namespace Rpom.Infrastructure.Ai.Chat;

internal sealed class AgentService(
    AzureChatCompletionClient client, IDbContext db, IDateTimeProvider clock,
    AssistantToolDispatcher dispatcher, ILogger<AgentService> logger)
    : IAgentService
{
    private const int MaxRounds = 6;

    public async Task<AgentTurnResult> RunAsync(
        int ownerStaffId,
        IReadOnlySet<string> effectivePermissions,
        long? conversationId,
        string userMessage,
        CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        AiConversation convo = await LoadOrCreateConversationAsync(ownerStaffId, conversationId, now, ct);
        int seq = convo.MessageCount;

        // Auto-title from the first user message of the session (once, not on every turn).
        if (convo.Title is null)
        {
            convo.Title = userMessage.Length <= 60 ? userMessage : userMessage[..60] + "…";
        }

        // System prompt carries today's date so the model resolves relative dates itself.
        var messages = new List<Msg>
        {
            // Ngày Việt Nam: mô hình dùng nó để hiểu "hôm nay", "hôm qua" của người dùng.
            new() { Role = "system", Content = AssistantTools.BuildSystemPrompt(VietnamTime.Local(now)) },
        };

        // Replay prior turns of THIS conversation (current session only) so follow-up questions
        // have context. Only USER/ASSISTANT text is persisted (tool traffic is not), so the replay
        // is a clean alternating transcript. Cap to the most recent turns to bound token cost.
        if (convo.Id != 0)
        {
            var history = await db.AiMessages
                .Where(m => m.ConversationId == convo.Id
                    && (m.Role == AiMessageRole.User || m.Role == AiMessageRole.Assistant))
                .OrderBy(m => m.SequenceNumber)
                .Select(m => new { m.Role, m.Content })
                .ToListAsync(ct);
            foreach (var h in history.TakeLast(20))
            {
                messages.Add(new Msg
                {
                    Role = h.Role == AiMessageRole.User ? "user" : "assistant",
                    Content = h.Content,
                });
            }
        }

        messages.Add(new Msg { Role = "user", Content = userMessage });
        db.AiMessages.Add(NewMessage(convo, AiMessageRole.User, userMessage, ++seq, now));

        var toolResults = new Dictionary<string, JsonElement>(); // resultId → data
        var visualizations = new List<AiVisualization>();
        string narrative = "";
        int rid = 0;
        int totalTokens = 0; // accumulated across all round trips of this turn
        for (int round = 0; round < MaxRounds; round++)
        {
            ChatCompletion? completion = await client.CompleteAsync(messages, AssistantTools.Defs, ct);
            if (completion is null)
            {
                return new AgentTurnResult(convo.Id,
                    "Xin lỗi, trợ lý AI hiện chưa phản hồi được (chưa cấu hình hoặc yêu cầu bị từ chối). Vui lòng thử lại hoặc diễn đạt câu hỏi khác.",
                    visualizations);
            }

            totalTokens += completion.TotalTokens;

            var calls = completion.Message.ToolCalls;
            if (completion.FinishReason == "tool_calls" && calls is { Count: > 0 })
            {
                messages.Add(new Msg { Role = "assistant", Content = completion.Message.Content, ToolCalls = calls });

                // Persist a TOOL_CALL message so the AI monitor screen can show what the model
                // requested this round; each individual tool run is logged against it below.
                var toolMsg = NewMessage(convo, AiMessageRole.ToolCall,
                    JsonSerializer.Serialize(calls.Select(c => new { c.Function.Name, c.Function.Arguments })),
                    ++seq, clock.UtcNow);
                db.AiMessages.Add(toolMsg);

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

                    db.AiToolCallLogs.Add(new AiToolCallLog
                    {
                        Message = toolMsg,
                        ToolName = call.Function.Name,
                        InputJson = NormalizeToolCallAuditInput(call.Function.Arguments),
                        OutputJson = execution.OutputJson,
                        Status = execution.Status,
                        ErrorMessage = AssistantToolDispatcher.BoundErrorMessage(execution.ErrorMessage),
                        LatencyMs = (int)callSw.ElapsedMilliseconds,
                        CreatedAt = clock.UtcNow,
                    });

                    messages.Add(new Msg { Role = "tool", ToolCallId = call.Id, Content = execution.OutputJson });
                }
                continue;
            }

            narrative = completion.Message.Content ?? "";
            break;
        }

        var assistantMsg = NewMessage(convo, AiMessageRole.Assistant, narrative, ++seq, clock.UtcNow);
        assistantMsg.VisualizationsJson = visualizations.Count > 0 ? JsonSerializer.Serialize(visualizations) : null;
        assistantMsg.TokenCount = totalTokens > 0 ? totalTokens : null; // whole-turn token cost, for the monitor screen
        db.AiMessages.Add(assistantMsg);
        convo.MessageCount = seq;
        convo.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);

        return new AgentTurnResult(convo.Id, narrative, visualizations);
    }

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

            IReadOnlyList<Dictionary<string, object?>>? inlineData =
                v.TryGetProperty("inlineData", out JsonElement inline)
                && inline.ValueKind == JsonValueKind.Array
                && IsFlatObjectArray(inline)
                    ? RowsFrom(inline)
                    : null;

            var visualization = new AiVisualization(kind, title, chartType, xField,
                series is null ? null : (IReadOnlyList<AiSeries>)series,
                columns is null ? null : (IReadOnlyList<AiColumn>)columns,
                metrics is null ? null : (IReadOnlyList<AiMetric>)metrics,
                ResolveDataRef(GetStr(v, "dataRef"), toolResults) ?? inlineData);

            if (IsRenderable(visualization))
            {
                list.Add(visualization);
            }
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
        bool isBoundedEnvelope = root.ValueKind == JsonValueKind.Object
            && root.TryGetProperty("rows", out _)
            && root.TryGetProperty("isTruncated", out truncatedElement);
        bool targetsRows = parts.Skip(1).Any(part => string.Equals(part, "rows", StringComparison.Ordinal));

        // A bounded envelope must name a concrete array; never let the legacy fallback
        // silently descend into its only top-level array (usually bounded rows).
        if (isBoundedEnvelope && parts.Length == 1)
        {
            return null;
        }

        for (int index = 1; index < parts.Length; index++)
        {
            string seg = parts[index];
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(seg, out var child))
            {
                node = child;
            }
            else if (index == 1 && seg == "data")
            {
                continue; // The cache already stores the inner payload; tolerate its wire-envelope segment.
            }
            else
            {
                return null;
            }
        }

        if (isBoundedEnvelope)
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
        if (node.ValueKind != JsonValueKind.Array || !IsFlatObjectArray(node))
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

    private static bool IsRenderable(AiVisualization visualization) => visualization.Kind switch
    {
        "chart" => visualization.ChartType is "line" or "bar" or "pie" or "area"
            && !string.IsNullOrWhiteSpace(visualization.XField)
            && visualization.Series is { Count: > 0 }
            && visualization.Series.All(series =>
                !string.IsNullOrWhiteSpace(series.Name) && !string.IsNullOrWhiteSpace(series.Field))
            && visualization.Data is { Count: > 0 }
            && HasFields(
                visualization.Data,
                visualization.Series.Select(series => series.Field).Prepend(visualization.XField)),
        "table" => visualization.Columns is { Count: > 0 }
            && visualization.Columns.All(column =>
                !string.IsNullOrWhiteSpace(column.Field) && !string.IsNullOrWhiteSpace(column.Header))
            && visualization.Data is { Count: > 0 }
            && HasFields(visualization.Data, visualization.Columns.Select(column => column.Field)),
        "kpi" => visualization.Metrics is { Count: > 0 }
            && visualization.Metrics.All(metric =>
                !string.IsNullOrWhiteSpace(metric.Label) && !string.IsNullOrWhiteSpace(metric.Value)),
        _ => false,
    };

    private static bool HasFields(
        IReadOnlyList<Dictionary<string, object?>> data,
        IEnumerable<string> fields) => data.All(row => fields.All(row.ContainsKey));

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

    private async Task<AiConversation> LoadOrCreateConversationAsync(
        int ownerStaffId, long? id, DateTime now, CancellationToken ct)
    {
        if (id is long existing)
        {
            var convo = await db.AiConversations.SingleOrDefaultAsync(
                conversation => conversation.Id == existing && conversation.OwnerStaffId == ownerStaffId,
                ct);
            if (convo is not null)
            {
                return convo;
            }
        }
        var created = new AiConversation
        {
            OwnerStaffId = ownerStaffId,
            Title = null,
            Status = AiConversationStatus.Active,
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
            MessageCount = 0,
        };
        db.AiConversations.Add(created);
        return created;
    }

    private static AiMessage NewMessage(AiConversation convo, string role, string content, int seq, DateTime now) =>
        new() { Conversation = convo, Role = role, Content = content, SequenceNumber = seq, CreatedAt = now };

    private static string? GetStr(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString() : null;
}
