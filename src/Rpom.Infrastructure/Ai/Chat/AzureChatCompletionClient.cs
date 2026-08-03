using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.Ai.Chat;

/// <summary>
///     Reusable Azure OpenAI (Foundry) Chat Completions caller. Same verified request shape as
///     LockSuggestionAdvisor: POST {endpoint}/openai/deployments/{deployment}/chat/completions
///     ?api-version=2025-01-01-preview, header api-key. Returns the assistant message so callers
///     can run their own tool loop.
/// </summary>
internal sealed class AzureChatCompletionClient(HttpClient http, IConfigValueService config)
{
    private const string ApiVersion = "2025-01-01-preview";
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Null when Azure is not configured (documented "chưa cấu hình AI" path).</summary>
    public async Task<ChatCompletion?> CompleteAsync(
        IReadOnlyList<ChatMessage> messages, IReadOnlyList<ChatTool>? tools, CancellationToken ct)
    {
        string? endpoint = await config.GetAsync(ConfigCodes.AzureOpenAiEndpoint, ct);
        string? apiKey = await config.GetAsync(ConfigCodes.AzureOpenAiApiKey, ct);
        string? deployment = await config.GetAsync(ConfigCodes.AzureOpenAiDeployment, ct);
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deployment))
            return null;

        string url = $"{endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(deployment)}/chat/completions?api-version={ApiVersion}";
        var body = new ChatRequest { Messages = messages.ToList(), Tools = tools?.ToList(), ToolChoice = tools is { Count: > 0 } ? "auto" : null };

        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body, options: Json) };
        req.Headers.TryAddWithoutValidation("api-key", apiKey);
        using HttpResponseMessage resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        ChatResponse? parsed = await resp.Content.ReadFromJsonAsync<ChatResponse>(Json, ct);
        var choice = parsed?.Choices?.FirstOrDefault();
        return choice is null ? null : new ChatCompletion(choice.Message, choice.FinishReason, parsed!.Usage?.TotalTokens ?? 0);
    }

    // ── request/response DTOs (verified shape — mirrors LockSuggestionAdvisor) ──
    public sealed class ChatMessage
    {
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("content")] public string? Content { get; set; }
        [JsonPropertyName("tool_calls")] public List<ChatToolCall>? ToolCalls { get; set; }
        [JsonPropertyName("tool_call_id")] public string? ToolCallId { get; set; }
    }
    public sealed class ChatToolCall
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("type")] public string Type { get; set; } = "function";
        [JsonPropertyName("function")] public ChatFunctionCall Function { get; set; } = new();
    }
    public sealed class ChatFunctionCall
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("arguments")] public string Arguments { get; set; } = "{}";
    }
    public sealed class ChatTool
    {
        [JsonPropertyName("type")] public string Type { get; set; } = "function";
        [JsonPropertyName("function")] public ChatFunctionDef Function { get; set; } = new();
    }
    public sealed class ChatFunctionDef
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("description")] public string Description { get; set; } = "";
        [JsonPropertyName("parameters")] public JsonElement Parameters { get; set; }
    }
    private sealed class ChatRequest
    {
        [JsonPropertyName("messages")] public List<ChatMessage> Messages { get; set; } = [];
        [JsonPropertyName("tools")] public List<ChatTool>? Tools { get; set; }
        [JsonPropertyName("tool_choice")] public string? ToolChoice { get; set; }
    }
    private sealed class ChatResponse
    {
        [JsonPropertyName("choices")] public List<Choice>? Choices { get; set; }
        [JsonPropertyName("usage")] public Usage? Usage { get; set; }
    }
    private sealed class Choice
    {
        [JsonPropertyName("message")] public ChatMessage Message { get; set; } = new();
        [JsonPropertyName("finish_reason")] public string? FinishReason { get; set; }
    }
    private sealed class Usage { [JsonPropertyName("total_tokens")] public int? TotalTokens { get; set; } }
}

internal sealed record ChatCompletion(
    AzureChatCompletionClient.ChatMessage Message, string? FinishReason, int TotalTokens);
