using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Ai.LockSuggestions.RunLockSuggestionPipeline;
using Rpom.Application.Configuration;
using Rpom.Domain.Ai;
using Rpom.Infrastructure.Ai.Chat;

namespace Rpom.Infrastructure.Ai;

/// <summary>
///     Azure OpenAI (Foundry) chat-completions advisor — the LLM veto layer (spec §2.2, §5).
///     Talks to the service over a hand-rolled Chat Completions POST rather than the
///     <c>Azure.AI.OpenAI</c> SDK: the resource endpoint verified working for this project is a
///     Foundry multi-service domain (<c>*.services.ai.azure.com</c>) with tool-calling confirmed only
///     against <c>api-version=2025-01-01-preview</c>. Azure.AI.OpenAI 2.1.0's
///     <c>AzureOpenAIClientOptions.ServiceVersion</c> enum only offers <c>V2024_06_01</c> /
///     <c>V2024_10_21</c> (reflection-verified: no constructor overload accepts an arbitrary
///     api-version string), so the SDK cannot reproduce the exact call that was proven to work.
///     Rather than gamble an unverified api-version against a Foundry resource, this class issues
///     the literal verified request shape: <c>POST {endpoint}/openai/deployments/{deployment}/
///     chat/completions?api-version=2025-01-01-preview</c> with header <c>api-key</c>.
/// </summary>
internal sealed class LockSuggestionAdvisor(
    HttpClient http,
    IDbContext db,
    IConfigValueService config,
    IDateTimeProvider clock,
    ILockSuggestionTools tools,
    ILogger<LockSuggestionAdvisor> logger) : ILockSuggestionAdvisor
{
    private const int MaxRoundTrips = 8;

    /// <summary>
    ///     Budget for the whole tool loop, not a single call. 30s was too tight: a real run against
    ///     gpt-5.1 took 24.8s over three round trips, so any prompt growth pushed it into
    ///     TaskCanceledException and silently fell back to the bare OR plan — the suggestion still
    ///     appeared, just with no AI review and no item reasons, which is hard to notice.
    ///     Nothing waits on this in the normal path (Quartz runs it every 15 minutes); only the
    ///     manual run-now endpoint has a caller, and a minute there is acceptable.
    /// </summary>
    private static readonly TimeSpan OverallTimeout = TimeSpan.FromSeconds(90);
    private const string ApiVersion = "2025-01-01-preview";

    private static readonly JsonSerializerOptions ApiJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<AdvisorResult?> AdviseAsync(OrRecommendation orPlan, CancellationToken ct)
    {
        string? endpoint = await config.GetAsync(ConfigCodes.AzureOpenAiEndpoint, ct);
        string? apiKey = await config.GetAsync(ConfigCodes.AzureOpenAiApiKey, ct);
        string? deployment = await config.GetAsync(ConfigCodes.AzureOpenAiDeployment, ct);
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deployment))
        {
            // Never log the key. Missing config is the documented "chưa qua AI" path.
            logger.LogInformation("Azure OpenAI not configured — shipping the OR plan as-is (\"chưa qua AI\").");
            return null;
        }

        DateTime now = clock.UtcNow;
        var validItemIds = orPlan.LockCandidates.Select(c => c.ItemId).ToHashSet();

        var conversation = new AiConversation
        {
            OwnerStaffId = null,
            Title = $"Lock suggestion — {now:yyyy-MM-dd HH:mm}",
            Status = AiConversationStatus.Active,
            StartedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.AiConversations.Add(conversation);

        int seq = 0;
        string systemPrompt = BuildSystemPrompt();
        string userPrompt = JsonSerializer.Serialize(new
        {
            now = orPlan.Now,
            horizonUntil = orPlan.HorizonUntil,
            scarceMaterials = orPlan.ScarceMaterials.Select(m => new
            {
                materialId = m.MaterialId,
                usableQty = m.UsableQty,
                requiredQty = m.RequiredQty,
                shortfallQty = m.ShortfallQty,
            }),
            lockCandidates = orPlan.LockCandidates.Select(c => new
            {
                itemId = c.ItemId,
                materialId = c.MaterialId,
                valueDensity = c.ValueDensity,
                projectedConsumption = c.ProjectedConsumption,
                revenueShare = c.RevenueShare,
            }),
            projectedGain = orPlan.ProjectedGain,
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

        db.AiMessages.Add(NewMessage(conversation, AiMessageRole.System, systemPrompt, ref seq, now));
        db.AiMessages.Add(NewMessage(conversation, AiMessageRole.User, userPrompt, ref seq, now));

        // Populated inside try; read back AFTER `finally` has run SaveChangesAsync so
        // conversation.Id (identity, assigned on INSERT) is actually available for AdvisorResult.
        AdvisorReply? reply = null;
        string? model = null;
        int tokenCount = 0;
        int latencyMs = 0;

        try
        {
            using var timeoutCts = new CancellationTokenSource(OverallTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            string requestUrl =
                $"{endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(deployment)}/chat/completions?api-version={ApiVersion}";

            var messages = new List<ApiMessage>
            {
                new() { Role = "system", Content = systemPrompt },
                new() { Role = "user", Content = userPrompt },
            };

            string? finalContent;
            (finalContent, model, tokenCount, latencyMs) =
                await RunToolLoopAsync(requestUrl, apiKey, messages, conversation, () => ++seq, linkedCts.Token);

            reply = finalContent is null ? null : AdvisorReply.Parse(finalContent, validItemIds);
            if (reply is null && finalContent is not null)
            {
                // one retry — "JSON only" reminder, no more tool calls expected
                messages.Add(new ApiMessage { Role = "assistant", Content = finalContent });
                messages.Add(new ApiMessage
                {
                    Role = "user",
                    Content = "Câu trả lời trước không phải JSON hợp lệ theo đúng schema. " +
                              "CHỈ trả lời bằng đúng JSON schema đã yêu cầu, không kèm text nào khác.",
                });
                db.AiMessages.Add(NewMessage(conversation, AiMessageRole.User,
                    "[retry] JSON only reminder", ref seq, clock.UtcNow));

                var (retryContent, retryModel, retryTokens, retryLatency) =
                    await RunToolLoopAsync(requestUrl, apiKey, messages, conversation, () => ++seq, linkedCts.Token,
                        allowTools: false);
                model ??= retryModel;
                tokenCount += retryTokens;
                latencyMs += retryLatency;
                reply = retryContent is null ? null : AdvisorReply.Parse(retryContent, validItemIds);
                finalContent = retryContent ?? finalContent;
            }

            // Record the assistant's final text even when it failed to parse — a broken answer
            // is exactly what needs inspecting later (spec §7).
            if (finalContent is not null)
                db.AiMessages.Add(NewMessage(conversation, AiMessageRole.Assistant, finalContent,
                    ref seq, clock.UtcNow, tokenCount));

            if (reply is null)
                logger.LogWarning("Advisor produced no parseable verdict after retry — falling back to OR plan.");
        }
        catch (Exception ex)
        {
            // The LLM step must never take the pipeline down with it.
            logger.LogError(ex, "Lock-suggestion advisor failed — falling back to OR plan.");
            reply = null;
        }
        finally
        {
            conversation.Status = AiConversationStatus.Ended;
            conversation.EndedAt = clock.UtcNow;
            conversation.MessageCount = seq;
            conversation.UpdatedAt = clock.UtcNow;
            // Persist whatever trace exists even on failure/timeout — a broken answer is exactly
            // what needs inspecting later (spec §7). Uses CancellationToken.None deliberately: our
            // own 30s advisor timeout must not also abort the save of the evidence it produced.
            await db.SaveChangesAsync(CancellationToken.None);
        }

        if (reply is null) return null;

        return new AdvisorResult(
            reply.Verdict, reply.KeptItemIds, reply.AddedItemIds, reply.ItemReasons, reply.Reasoning,
            reply.ProjectedGain, reply.HorizonUntil, reply.HorizonBasis,
            conversation.Id, model, latencyMs, tokenCount);
    }

    private async Task<(string? Content, string? Model, int TokenCount, int LatencyMs)> RunToolLoopAsync(
        string requestUrl, string apiKey, List<ApiMessage> messages, AiConversation conversation,
        Func<int> nextSeq, CancellationToken ct, bool allowTools = true)
    {
        string? model = null;
        int totalTokens = 0;
        var sw = Stopwatch.StartNew();

        for (int round = 0; round < MaxRoundTrips; round++)
        {
            var reqBody = new ChatRequest
            {
                Messages = messages,
                Tools = allowTools ? ToolDefs : null,
                ToolChoice = allowTools ? "auto" : null,
            };

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, requestUrl)
            {
                Content = JsonContent.Create(reqBody, options: ApiJson),
            };
            httpReq.Headers.TryAddWithoutValidation("api-key", apiKey);

            using HttpResponseMessage httpResp = await http.SendAsync(httpReq, ct);
            httpResp.EnsureSuccessStatusCode();
            ChatResponse? body = await httpResp.Content.ReadFromJsonAsync<ChatResponse>(ApiJson, ct);
            model ??= body?.Model;
            if (body?.Usage?.TotalTokens is int t) totalTokens += t;

            ChatChoice? choice = body?.Choices?.FirstOrDefault();
            if (choice is null) break; // malformed response — surface as "no final content"

            if (allowTools && choice.FinishReason == "tool_calls" && choice.Message.ToolCalls is { Count: > 0 } calls)
            {
                messages.Add(new ApiMessage { Role = "assistant", Content = choice.Message.Content, ToolCalls = calls });

                var toolMsg = NewMessage(conversation, AiMessageRole.ToolCall,
                    JsonSerializer.Serialize(calls.Select(c => new { c.Function.Name, c.Function.Arguments })),
                    nextSeq, clock.UtcNow);
                db.AiMessages.Add(toolMsg);

                foreach (ApiToolCall call in calls)
                {
                    var callSw = Stopwatch.StartNew();
                    string output;
                    string status = AiToolCallStatus.Success;
                    string? error = null;
                    try
                    {
                        output = await InvokeToolAsync(call.Function.Name, call.Function.Arguments, ct);
                    }
                    catch (Exception ex)
                    {
                        output = "{}";
                        status = AiToolCallStatus.Error;
                        error = ex.Message;
                        logger.LogWarning(ex, "Advisor tool {Tool} failed", call.Function.Name);
                    }
                    callSw.Stop();

                    db.AiToolCallLogs.Add(new AiToolCallLog
                    {
                        Message = toolMsg,
                        ToolName = call.Function.Name,
                        InputJson = AgentService.NormalizeToolCallAuditInput(call.Function.Arguments),
                        OutputJson = status == AiToolCallStatus.Success ? output : null,
                        Status = status,
                        ErrorMessage = error,
                        LatencyMs = (int)callSw.ElapsedMilliseconds,
                        CreatedAt = clock.UtcNow,
                    });

                    messages.Add(new ApiMessage { Role = "tool", ToolCallId = call.Id, Content = output });
                }

                continue;
            }

            sw.Stop();
            return (choice.Message.Content, model, totalTokens, (int)sw.ElapsedMilliseconds);
        }

        sw.Stop();
        // Ran out of round trips still requesting tools — no final verdict.
        return (null, model, totalTokens, (int)sw.ElapsedMilliseconds);
    }

    private Task<string> InvokeToolAsync(string name, string argumentsJson, CancellationToken ct)
    {
        JsonElement args = string.IsNullOrWhiteSpace(argumentsJson)
            ? default
            : JsonDocument.Parse(argumentsJson).RootElement;

        return name switch
        {
            "getCurrentSituation" => tools.GetCurrentSituationAsync(ct),
            "getRestaurantContext" => tools.GetRestaurantContextAsync(ct),
            "getUpcomingReservations" => tools.GetUpcomingReservationsAsync(GetInt(args, "hours", 4), ct),
            "getIngredientHistory" => tools.GetIngredientHistoryAsync(
                GetInt(args, "ingredientId", 0), GetInt(args, "days", 14), ct),
            "getDishDetails" => tools.GetDishDetailsAsync(GetIntArray(args, "itemIds"), ct),
            "getAlternativeDishes" => tools.GetAlternativeDishesAsync(GetInt(args, "ingredientId", 0), ct),
            _ => Task.FromResult("{\"error\":\"unknown tool\"}"),
        };
    }

    private static int GetInt(JsonElement args, string prop, int fallback) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(prop, out JsonElement el) && el.TryGetInt32(out int v)
            ? v : fallback;

    private static IReadOnlyList<int> GetIntArray(JsonElement args, string prop)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(prop, out JsonElement el)
            || el.ValueKind != JsonValueKind.Array) return [];
        return el.EnumerateArray().Where(e => e.TryGetInt32(out _)).Select(e => e.GetInt32()).ToList();
    }

    private static AiMessage NewMessage(
        AiConversation conversation, string role, string content, ref int seq, DateTime now, int? tokenCount = null)
    {
        seq++;
        return new AiMessage
        {
            Conversation = conversation,
            Role = role,
            Content = content,
            SequenceNumber = seq,
            TokenCount = tokenCount,
            CreatedAt = now,
        };
    }

    private static AiMessage NewMessage(
        AiConversation conversation, string role, string content, Func<int> nextSeq, DateTime now, int? tokenCount = null) =>
        new()
        {
            Conversation = conversation,
            Role = role,
            Content = content,
            SequenceNumber = nextSeq(),
            TokenCount = tokenCount,
            CreatedAt = now,
        };

    /// <summary>Vietnamese system prompt carrying spec §5's hard rules verbatim in spirit.</summary>
    private static string BuildSystemPrompt() => """
        Bạn là trợ lý AI kiểm chứng gợi ý khoá món ăn (lock suggestion) cho hệ thống POS nhà hàng.
        Một thuật toán OR (fractional-knapsack) đã tính toán và đề xuất khoá một số món để bảo toàn
        doanh thu khi nguyên liệu sắp cạn. Nhiệm vụ của bạn là kiểm chứng — KHÔNG phải tính lại — đề xuất đó.

        QUY TẮC BẮT BUỘC:
        1. Các con số của OR (usableQty, requiredQty, valueDensity, projectedGain, ...) là SỐ THẬT đã
           tính đúng bằng toán học — KHÔNG được tính lại. Nếu nghi ngờ đầu vào (vd tồn kho, dự báo nhu
           cầu) không đúng thực tế, hãy dùng CÔNG CỤ để kiểm chứng, không tự suy đoán.
        2. Ghi chú ngữ cảnh của chủ quán (getRestaurantContext) có thể ghi đè thứ tự ưu tiên của OR,
           nhưng KHÔNG BAO GIỜ được làm điều đó âm thầm — phải nêu rõ tên món và chỉ dẫn của chủ quán
           trong "reasoning".
        3. REJECT là một kết luận hợp lệ (vd: "tốc độ bán hôm nay bình thường, đơn hàng đột biến chỉ là
           đơn catering một lần") — trả về danh sách khoá rỗng kèm lý do rõ ràng.
        4. Mọi khẳng định trong "reasoning" PHẢI dẫn chứng đã kiểm tra qua công cụ nào — một khẳng định
           không có bằng chứng từ công cụ chỉ là phỏng đoán, không được chấp nhận.
        5. "reason" của TỪNG MÓN được hiển thị thẳng cho ĐẦU BẾP trên màn hình bếp, không phải cho kỹ
           thuật viên. Viết như đang giải thích cho đồng nghiệp trong bếp để họ đồng ý ngừng bán món:
           - TUYỆT ĐỐI KHÔNG dùng thuật ngữ nội bộ: valueDensity, itemId, materialId, ingredientId,
             OR, knapsack, projectedGain, usableQty, requiredQty, shortfall, keep=true/false.
           - Gọi món và nguyên liệu bằng TÊN, không bằng mã số.
           - Nói theo ngôn ngữ nhà hàng: món này tốn nhiều thịt bò mà bán được ít tiền hơn món khác;
             món kia nằm trong combo nên khoá sẽ hỏng cả combo; món nọ là món signature khách hay hỏi.
           - 1-2 câu, nêu ĐÁNH ĐỔI cụ thể để người đọc thấy hợp lý mà làm theo.
           "reasoning" tổng hợp thì ngược lại — vẫn giữ chi tiết kiểm chứng và tên công cụ, vì nó dùng
           để tra soát chứ không hiển thị mặc định.

        Bạn có 6 công cụ chỉ đọc (read-only), không có quyền truy cập internet. Dùng chúng để kiểm
        chứng: thời gian/ca hiện tại và tốc độ bán so với baseline, ghi chú ngữ cảnh chủ quán, đặt bàn
        sắp tới, lịch sử tiêu hao nguyên liệu, chi tiết món (giá, BOM, có thuộc set menu không, đang
        khoá hay chưa), và món thay thế không dùng nguyên liệu khan hiếm.

        Khi đã kiểm chứng xong, trả lời DUY NHẤT bằng JSON đúng schema sau (không kèm text nào khác,
        không markdown code fence):
        {
          "verdict": "ACCEPT" | "MODIFY" | "REJECT",
          "itemsToLock": [ { "itemId": 1, "keep": true, "reason": "1-2 câu tiếng Việt cho đầu bếp — xem quy tắc 5" } ],
          "addedItems": [ { "itemId": 9, "reason": "1-2 câu tiếng Việt cho đầu bếp — xem quy tắc 5" } ],
          "reasoning": "tổng hợp bằng tiếng Việt — nêu rõ đã kiểm chứng gì qua công cụ nào",
          "horizonUntil": null,
          "horizonBasis": null,
          "projectedGain": null
        }
        Chỉ liệt kê trong "itemsToLock" các itemId có trong danh sách đề xuất của OR (đính kèm trong
        tin nhắn người dùng). "keep": false nghĩa là bạn gỡ món đó khỏi danh sách khoá; bỏ qua một
        itemId hoặc "keep": true nghĩa là giữ nguyên đề xuất của OR cho món đó.
        """;

    // ── verified Chat Completions REST shape (see class summary) ──────────────

    private static readonly List<ApiTool> ToolDefs =
    [
        Tool("getCurrentSituation",
            "Thời gian hiện tại, ca đang chạy, giờ còn lại, tốc độ bán hôm nay so với cùng thứ 4 tuần trước, nhu cầu PENDING đã cam kết.",
            """{"type":"object","properties":{}}"""),
        Tool("getRestaurantContext",
            "Ghi chú tự do của chủ quán: ưu tiên kinh doanh, nhịp nhập hàng.",
            """{"type":"object","properties":{}}"""),
        Tool("getUpcomingReservations",
            "Đặt bàn đã xác nhận (BOOKED) trong N giờ tới: giờ đến, số khách, khu vực.",
            """{"type":"object","properties":{"hours":{"type":"integer"}},"required":["hours"]}"""),
        Tool("getIngredientHistory",
            "Lịch sử tiêu hao (DEDUCT) của một nguyên liệu theo giờ trong ngày và theo thứ trong tuần.",
            """{"type":"object","properties":{"ingredientId":{"type":"integer"},"days":{"type":"integer"}},"required":["ingredientId","days"]}"""),
        Tool("getDishDetails",
            "Giá bán, định lượng BOM, có thuộc set menu không, trạng thái khoá hiện tại của các món.",
            """{"type":"object","properties":{"itemIds":{"type":"array","items":{"type":"integer"}}},"required":["itemIds"]}"""),
        Tool("getAlternativeDishes",
            "Món thay thế không dùng nguyên liệu đang khan hiếm, sắp xếp theo doanh số 30 ngày.",
            """{"type":"object","properties":{"ingredientId":{"type":"integer"}},"required":["ingredientId"]}"""),
    ];

    private static ApiTool Tool(string name, string description, string parametersJson) => new()
    {
        Function = new ApiFunctionDef
        {
            Name = name,
            Description = description,
            Parameters = JsonDocument.Parse(parametersJson).RootElement.Clone(),
        },
    };

    private sealed class ChatRequest
    {
        [JsonPropertyName("messages")] public List<ApiMessage> Messages { get; set; } = [];
        [JsonPropertyName("tools")] public List<ApiTool>? Tools { get; set; }
        [JsonPropertyName("tool_choice")] public string? ToolChoice { get; set; }
    }

    private sealed class ApiMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("content")] public string? Content { get; set; }
        [JsonPropertyName("tool_calls")] public List<ApiToolCall>? ToolCalls { get; set; }
        [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    }

    private sealed class ApiToolCall
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("type")] public string Type { get; set; } = "function";
        [JsonPropertyName("function")] public ApiFunctionCall Function { get; set; } = new();
    }

    private sealed class ApiFunctionCall
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("arguments")] public string Arguments { get; set; } = "{}";
    }

    private sealed class ApiTool
    {
        [JsonPropertyName("type")] public string Type { get; set; } = "function";
        [JsonPropertyName("function")] public ApiFunctionDef Function { get; set; } = new();
    }

    private sealed class ApiFunctionDef
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("description")] public string Description { get; set; } = "";
        [JsonPropertyName("parameters")] public JsonElement Parameters { get; set; }
    }

    private sealed class ChatResponse
    {
        [JsonPropertyName("choices")] public List<ChatChoice>? Choices { get; set; }
        [JsonPropertyName("usage")] public ChatUsage? Usage { get; set; }
        [JsonPropertyName("model")] public string? Model { get; set; }
    }

    private sealed class ChatChoice
    {
        [JsonPropertyName("message")] public ApiMessage Message { get; set; } = new();
        [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
    }

    private sealed class ChatUsage
    {
        [JsonPropertyName("prompt_tokens")] public int? PromptTokens { get; set; }
        [JsonPropertyName("completion_tokens")] public int? CompletionTokens { get; set; }
        [JsonPropertyName("total_tokens")] public int? TotalTokens { get; set; }
    }
}
