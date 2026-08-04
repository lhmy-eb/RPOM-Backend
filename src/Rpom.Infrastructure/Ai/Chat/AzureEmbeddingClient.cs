using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;

namespace Rpom.Infrastructure.Ai.Chat;

internal sealed class AzureEmbeddingClient(HttpClient http, IConfigValueService config) : IEmbeddingService
{
    private const string ApiVersion = "2025-01-01-preview";
    private static readonly JsonSerializerOptions Json = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public async Task<float[]?> EmbedAsync(string text, CancellationToken ct)
    {
        string? endpoint = await config.GetAsync(ConfigCodes.AzureOpenAiEndpoint, ct);
        string? apiKey = await config.GetAsync(ConfigCodes.AzureOpenAiApiKey, ct);
        string? deployment = await config.GetAsync(ConfigCodes.AzureOpenAiEmbeddingDeployment, ct);
        if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deployment))
            return null;

        string url = $"{endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(deployment)}/embeddings?api-version={ApiVersion}";
        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new EmbedRequest { Input = text }, options: Json),
        };
        req.Headers.TryAddWithoutValidation("api-key", apiKey);
        using HttpResponseMessage resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        EmbedResponse? body = await resp.Content.ReadFromJsonAsync<EmbedResponse>(Json, ct);
        return body?.Data?.FirstOrDefault()?.Embedding;
    }

    private sealed class EmbedRequest
    {
        [JsonPropertyName("input")] public string Input { get; set; } = "";
    }
    private sealed class EmbedResponse
    {
        [JsonPropertyName("data")] public List<EmbedItem>? Data { get; set; }
    }
    private sealed class EmbedItem
    {
        [JsonPropertyName("embedding")] public float[]? Embedding { get; set; }
    }
}
