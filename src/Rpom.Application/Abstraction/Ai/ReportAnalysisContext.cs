using System.Text.Json;
using System.Text.Json.Serialization;

namespace Rpom.Application.Abstraction.Ai;

public sealed record ReportAnalysisContext
{
    [JsonConstructor]
    public ReportAnalysisContext(
        string? reportType,
        JsonElement filters,
        int? selectedItemId,
        JsonElement data)
    {
        ReportType = reportType ?? string.Empty;
        Filters = CloneOrUndefined(filters);
        SelectedItemId = selectedItemId;
        Data = CloneOrUndefined(data);
    }

    public string ReportType { get; }
    public JsonElement Filters { get; }
    public int? SelectedItemId { get; }
    public JsonElement Data { get; }

    private static JsonElement CloneOrUndefined(JsonElement element)
    {
        try
        {
            return element.ValueKind == JsonValueKind.Undefined ? default : element.Clone();
        }
        catch (ObjectDisposedException)
        {
            return default;
        }
    }
}

public sealed record NormalizedReportAnalysisContext(
    string Json,
    bool IsTruncated,
    int TotalItems,
    int IncludedItems);
