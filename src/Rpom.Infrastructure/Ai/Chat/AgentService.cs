using System.Diagnostics;
using System.Text.Json;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pgvector.EntityFrameworkCore;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Inventory.GetStockDashboard;
using Rpom.Application.Reports;
using Rpom.Application.Reports.IngredientConsumption;
using Rpom.Application.Reports.ItemReport;
using Rpom.Application.Reports.RevenueReport;
using Rpom.Application.Reports.ShiftReport;
using Rpom.Application.Reports.TopSellerReport;
using Rpom.Domain.Ai;
using Msg = Rpom.Infrastructure.Ai.Chat.AzureChatCompletionClient.ChatMessage;

namespace Rpom.Infrastructure.Ai.Chat;

internal sealed class AgentService(
    AzureChatCompletionClient client, ISender sender, IDbContext db, IDateTimeProvider clock,
    IEmbeddingService embedding, ILogger<AgentService> logger)
    : IAgentService
{
    private const int MaxRounds = 6;

    public async Task<AgentTurnResult> RunAsync(int ownerStaffId, long? conversationId, string userMessage, CancellationToken ct)
    {
        DateTime now = clock.UtcNow;
        AiConversation convo = await LoadOrCreateConversationAsync(ownerStaffId, conversationId, now, ct);
        int seq = convo.MessageCount;

        // Auto-title from the first user message of the session (once, not on every turn).
        if (convo.Title is null)
            convo.Title = userMessage.Length <= 60 ? userMessage : userMessage[..60] + "…";

        // System prompt carries today's date so the model resolves relative dates itself.
        var messages = new List<Msg>
        {
            new() { Role = "system", Content = AssistantTools.BuildSystemPrompt(now) },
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
                messages.Add(new Msg
                {
                    Role = h.Role == AiMessageRole.User ? "user" : "assistant",
                    Content = h.Content,
                });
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
                return new AgentTurnResult(convo.Id,
                    "Xin lỗi, trợ lý AI hiện chưa phản hồi được (chưa cấu hình hoặc yêu cầu bị từ chối). Vui lòng thử lại hoặc diễn đạt câu hỏi khác.",
                    visualizations);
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
                    string output;
                    string status = AiToolCallStatus.Success;
                    string? error = null;
                    try
                    {
                        (output, rid) = await DispatchToolAsync(call.Function.Name, call.Function.Arguments,
                            toolResults, visualizations, rid, ct);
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
                        status = AiToolCallStatus.Error;
                        error = ex.Message;
                        output = JsonSerializer.Serialize(new
                        {
                            error = "tool_execution_failed",
                            tool = call.Function.Name,
                            note = "Không lấy được dữ liệu từ công cụ này. Hãy nói rõ với người dùng nếu không thể trả lời.",
                        });
                    }
                    callSw.Stop();

                    db.AiToolCallLogs.Add(new AiToolCallLog
                    {
                        Message = toolMsg,
                        ToolName = call.Function.Name,
                        InputJson = call.Function.Arguments,
                        OutputJson = status == AiToolCallStatus.Success ? output : null,
                        Status = status,
                        ErrorMessage = error,
                        LatencyMs = (int)callSw.ElapsedMilliseconds,
                        CreatedAt = clock.UtcNow,
                    });

                    messages.Add(new Msg { Role = "tool", ToolCallId = call.Id, Content = output });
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

    private async Task<(string Output, int NextRid)> DispatchToolAsync(
        string name, string argsJson, Dictionary<string, JsonElement> toolResults,
        List<AiVisualization> visualizations, int rid, CancellationToken ct)
    {
        JsonElement args = string.IsNullOrWhiteSpace(argsJson)
            ? default : JsonDocument.Parse(argsJson).RootElement;

        if (name == "getSalesByPeriod")
        {
            DateTime? from = ParseDate(args, "fromDate");
            DateTime? to = ParseDate(args, "toDate");
            var filter = new ReportFilter(from, to, null, null, null, null);
            var res = await sender.Send(new RevenueReport.Query(filter, "day"), ct);
            var payload = new
            {
                total = res.Value.TotalRevenue,
                bills = res.Value.BillCount,
                avgPerBill = res.Value.AverageBill,
                daily = res.Value.RevenueTrend.Select(p => new { day = p.Label, revenue = p.CurrentRevenue }),
            };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "getTopSellers")
        {
            DateTime? from = ParseDate(args, "fromDate");
            DateTime? to = ParseDate(args, "toDate");
            int topN = GetInt(args, "topN", 10);
            string by = GetStr(args, "by") ?? "revenue";
            var res = await sender.Send(new TopSellerReport.Query(new ReportFilter(from, to, null, null, null, null), topN, by), ct);
            var payload = new { items = res.Value.Select(x => new { rank = x.Rank, itemName = x.ItemName, quantity = x.TotalQuantity, revenue = x.TotalRevenue, pct = x.PercentageOfTotal }) };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "analyzeItemPerformance")
        {
            DateTime? from = ParseDate(args, "fromDate");
            DateTime? to = ParseDate(args, "toDate");
            var res = await sender.Send(new ItemReport.Query(new ReportFilter(from, to, null, null, null, null)), ct);
            var payload = new { items = res.Value.Select(x => new { itemName = x.ItemName, uom = x.UomCode, quantity = x.TotalQuantity, revenue = x.TotalRevenue, discount = x.TotalDiscount, bills = x.BillCount }) };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "compareSalesPeriods")
        {
            var a = await sender.Send(new RevenueReport.Query(new ReportFilter(ParseDate(args, "fromA"), ParseDate(args, "toA"), null, null, null, null), "day"), ct);
            var b = await sender.Send(new RevenueReport.Query(new ReportFilter(ParseDate(args, "fromB"), ParseDate(args, "toB"), null, null, null, null), "day"), ct);
            decimal ra = a.Value.TotalRevenue, rb = b.Value.TotalRevenue;
            decimal changePct = rb > 0 ? (ra - rb) / rb * 100 : 0;
            var payload = new
            {
                periodA = new { revenue = ra, bills = a.Value.BillCount, avgPerBill = a.Value.AverageBill },
                periodB = new { revenue = rb, bills = b.Value.BillCount, avgPerBill = b.Value.AverageBill },
                changePct,
            };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "getStockLevel")
        {
            string? search = GetStr(args, "search");
            bool? lowOnly = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("lowOnly", out var lo) && lo.ValueKind is JsonValueKind.True or JsonValueKind.False ? lo.GetBoolean() : null;
            var res = await sender.Send(new GetStockDashboard.Query(search, lowOnly), ct);
            var payload = new { items = res.Value.Select(x => new { itemName = x.ItemName, uom = x.BaseUomCode, currentQty = x.CurrentQty, reserved = x.ReservedQty, threshold = x.LowStockThreshold }) };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "getIngredientConsumption")
        {
            DateTime? from = ParseDate(args, "fromDate");
            DateTime? to = ParseDate(args, "toDate");
            var res = await sender.Send(new IngredientConsumption.Query(new ReportFilter(from, to, null, null, null, null)), ct);
            var payload = new { items = res.Value.Select(x => new { ingredient = x.IngredientName, uom = x.BaseUomCode, consumed = x.TotalConsumedQty, currentStock = x.CurrentStock, percentUsed = x.PercentUsed }) };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "getCashVariance")
        {
            DateTime? from = ParseDate(args, "fromDate");
            DateTime? to = ParseDate(args, "toDate");
            var res = await sender.Send(new ShiftReport.Query(new ReportFilter(from, to, null, null, null, null)), ct);
            var payload = new { sessions = res.Value.Select(x => new { counter = x.CounterName, shift = x.ShiftName, staff = x.ClosedByStaffName, openingCash = x.OpeningCash, expected = x.ExpectedClosingCash, actual = x.ActualClosingCash, variance = x.Variance, revenue = x.TotalRevenue }) };
            string id = $"r{++rid}";
            toolResults[id] = JsonSerializer.SerializeToElement(payload);
            return (JsonSerializer.Serialize(new { resultId = id, data = payload }), rid);
        }

        if (name == "explainConcept")
        {
            string query = GetStr(args, "query") ?? "";
            float[]? qv = string.IsNullOrWhiteSpace(query) ? null : await embedding.EmbedAsync(query, ct);
            if (qv is null)
                return ("""{"matches":[],"note":"Tri thức nhà hàng chưa được cấu hình hoặc câu hỏi rỗng."}""", rid);
            var matches = await RetrieveKnowledgeAsync(db, qv, 4, ct);
            var payload = new { matches = matches.Select(m => new { source = m.SourceRef, content = m.ChunkText }) };
            return (JsonSerializer.Serialize(payload), rid);
        }

        if (name == "presentReport")
        {
            visualizations.AddRange(BuildVisualizations(args, toolResults));
            return ("""{"ok":true}""", rid);
        }

        return ("""{"error":"unknown tool"}""", rid);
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
            || vizArr.ValueKind != JsonValueKind.Array) return list;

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
        if (string.IsNullOrWhiteSpace(dataRef)) return null;
        string[] parts = dataRef.Split('.');
        if (!toolResults.TryGetValue(parts[0], out JsonElement node)) return null;

        // Walk the remaining path segments. Tolerate a "data" segment the model may add by
        // mirroring the tool-output envelope ({resultId, data:{...}}) even though the cache
        // stores only the inner payload — skip any segment that doesn't resolve but is "data".
        foreach (string seg in parts.Skip(1))
        {
            if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(seg, out var child))
                node = child;
            else if (seg == "data")
                continue; // envelope wrapper the model hallucinated; ignore
            else
                return null;
        }

        // Forgiving fallback: the model sometimes refs the result object (e.g. "r1") instead of
        // its array field. If the node is an object with exactly one array property, descend.
        if (node.ValueKind == JsonValueKind.Object)
        {
            var arrays = node.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array).ToList();
            if (arrays.Count == 1) node = arrays[0].Value;
        }
        if (node.ValueKind != JsonValueKind.Array) return null;
        return RowsFrom(node);
    }

    private async Task<AiConversation> LoadOrCreateConversationAsync(
        int ownerStaffId, long? id, DateTime now, CancellationToken ct)
    {
        if (id is long existing)
        {
            var convo = await db.AiConversations.FindAsync([existing], ct);
            if (convo is not null) return convo; // do not overwrite an existing conversation's owner
        }
        var created = new AiConversation
        {
            OwnerStaffId = ownerStaffId, Title = null, Status = AiConversationStatus.Active,
            StartedAt = now, CreatedAt = now, UpdatedAt = now, MessageCount = 0,
        };
        db.AiConversations.Add(created);
        return created;
    }

    private static AiMessage NewMessage(AiConversation convo, string role, string content, int seq, DateTime now) =>
        new() { Conversation = convo, Role = role, Content = content, SequenceNumber = seq, CreatedAt = now };

    private static DateTime? ParseDate(JsonElement args, string prop) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(prop, out var el)
        && DateTime.TryParse(el.GetString(), out var d) ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : null;

    private static string? GetStr(JsonElement e, string prop) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
        ? v.GetString() : null;

    private static int GetInt(JsonElement args, string prop, int fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(prop, out var el) && el.TryGetInt32(out int v)
            ? v : fallback;
}
