using System.Text.Json;
using System.Text.Json.Nodes;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Ai.AnalysisPrompts;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat;

internal sealed class ReportAnalysisContextNormalizer
{
    internal const int MaximumRequestCharacters = 128_000;
    internal const int ModelContextCharacterBudget = 24_000;
    internal const int MaximumNestingDepth = 12;

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);
    private static readonly Error InvalidContext = new(
        "ReportAnalysisContext.Invalid",
        "Report analysis context is invalid.",
        ErrorType.Validation);

    public Result<NormalizedReportAnalysisContext> Normalize(ReportAnalysisContext? context)
    {
        try
        {
            if (!IsValid(context))
            {
                return Failure();
            }

            string requestJson = JsonSerializer.Serialize(context, WebJson);
            if (requestJson.Length > MaximumRequestCharacters)
            {
                return Failure();
            }

            return context!.Data.ValueKind switch
            {
                JsonValueKind.Array => NormalizeArray(context),
                JsonValueKind.Object => NormalizeObject(context),
                _ => Failure(),
            };
        }
        catch (Exception exception) when (exception is JsonException
                                          or InvalidOperationException
                                          or NotSupportedException
                                          or ArgumentException)
        {
            return Failure();
        }
    }

    private static Result<NormalizedReportAnalysisContext> NormalizeArray(ReportAnalysisContext context)
    {
        JsonElement[] items = context.Data.EnumerateArray().Select(item => item.Clone()).ToArray();
        int totalItems = CountRepresentedItems(context.Data);
        string exactJson = SerializeEnvelope(context, context.Data, false, totalItems, totalItems);
        if (IsWithinModelContextBudget(exactJson))
        {
            return new NormalizedReportAnalysisContext(exactJson, false, totalItems, totalItems);
        }

        int low = 0;
        int high = totalItems;
        string? bestJson = null;
        while (low <= high)
        {
            int includedItems = low + ((high - low) / 2);
            JsonElement boundedData = JsonSerializer.SerializeToElement(items.AsSpan(0, includedItems).ToArray(), WebJson);
            string candidate = SerializeEnvelope(context, boundedData, includedItems < totalItems, totalItems, includedItems);
            if (IsWithinModelContextBudget(candidate))
            {
                bestJson = candidate;
                low = includedItems + 1;
            }
            else
            {
                high = includedItems - 1;
            }
        }

        if (bestJson is null)
        {
            return Failure();
        }

        int included = high;
        return new NormalizedReportAnalysisContext(bestJson, included < totalItems, totalItems, included);
    }

    private static Result<NormalizedReportAnalysisContext> NormalizeObject(ReportAnalysisContext context)
    {
        int totalItems = CountRepresentedItems(context.Data);
        string exactJson = SerializeEnvelope(context, context.Data, false, totalItems, totalItems);
        if (IsWithinModelContextBudget(exactJson))
        {
            return new NormalizedReportAnalysisContext(exactJson, false, totalItems, totalItems);
        }

        JsonNode? boundedData = JsonNode.Parse(context.Data.GetRawText());
        if (boundedData is not JsonObject)
        {
            return Failure();
        }

        int includedItems = totalItems;
        while (true)
        {
            if (includedItems == 0)
            {
                return Failure();
            }

            int targetRemoval = Math.Max(1, includedItems / 4);
            int removed = RemoveArrayItemsFromEnd(boundedData, targetRemoval);
            if (removed == 0)
            {
                return Failure();
            }

            includedItems -= removed;

            JsonElement boundedElement = JsonSerializer.SerializeToElement(boundedData, WebJson);
            string candidate = SerializeEnvelope(context, boundedElement, true, totalItems, includedItems);
            if (IsWithinModelContextBudget(candidate))
            {
                return new NormalizedReportAnalysisContext(candidate, true, totalItems, includedItems);
            }
        }
    }

    private static bool IsValid(ReportAnalysisContext? context) =>
        context is not null
        && AiAnalysisPromptCatalog.IsValidReportType(context.ReportType)
        && context.Filters.ValueKind == JsonValueKind.Object
        && context.Data.ValueKind is JsonValueKind.Array or JsonValueKind.Object
        && IsWithinDepthLimit(context.Filters)
        && IsWithinDepthLimit(context.Data);

    internal static bool IsWithinDepthLimit(JsonElement element, int containerDepth = 0)
    {
        if (element.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
        {
            return true;
        }

        int nextDepth = containerDepth + 1;
        if (nextDepth > MaximumNestingDepth)
        {
            return false;
        }

        return element.ValueKind == JsonValueKind.Array
            ? element.EnumerateArray().All(item => IsWithinDepthLimit(item, nextDepth))
            : element.EnumerateObject().All(property => IsWithinDepthLimit(property.Value, nextDepth));
    }

    internal static bool IsWithinModelContextBudget(string normalizedContextJson) =>
        normalizedContextJson.Length <= ModelContextCharacterBudget;

    internal static bool IsWithinModelContextBudget(JsonElement normalizedContext) =>
        IsWithinModelContextBudget(SerializeNormalizedEnvelope(normalizedContext));

    internal static string SerializeNormalizedEnvelope(JsonElement normalizedContext) =>
        JsonSerializer.Serialize(normalizedContext, WebJson);

    internal static int CountRepresentedItems(JsonElement data) => data.ValueKind switch
    {
        JsonValueKind.Array => data.GetArrayLength(),
        JsonValueKind.Object => CountArrayItems(data),
        _ => -1,
    };

    private static int CountArrayItems(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Array => element.GetArrayLength() + element.EnumerateArray().Sum(CountArrayItems),
        JsonValueKind.Object => element.EnumerateObject().Sum(property => CountArrayItems(property.Value)),
        _ => 0,
    };

    private static int CountArrayItems(JsonNode? node) => node switch
    {
        JsonArray array => array.Count + array.Sum(CountArrayItems),
        JsonObject value => value.Sum(property => CountArrayItems(property.Value)),
        _ => 0,
    };

    private static int RemoveArrayItemsFromEnd(JsonNode? node, int targetRemoval)
    {
        int removed = 0;
        switch (node)
        {
            case JsonObject value:
                foreach (KeyValuePair<string, JsonNode?> property in value.Reverse())
                {
                    removed += RemoveArrayItemsFromEnd(property.Value, targetRemoval - removed);
                    if (removed >= targetRemoval)
                    {
                        break;
                    }
                }

                break;

            case JsonArray array:
                for (int index = array.Count - 1; index >= 0 && removed < targetRemoval; index--)
                {
                    removed += RemoveArrayItemsFromEnd(array[index], targetRemoval - removed);
                }

                while (array.Count > 0 && removed < targetRemoval)
                {
                    JsonNode? removedNode = array[^1];
                    removed += 1 + CountArrayItems(removedNode);
                    array.RemoveAt(array.Count - 1);
                }

                break;
        }

        return removed;
    }

    private static string SerializeEnvelope(
        ReportAnalysisContext context,
        JsonElement data,
        bool isTruncated,
        int totalItems,
        int includedItems) =>
        JsonSerializer.Serialize(
            new ReportAnalysisEnvelope(
                context.ReportType,
                context.Filters,
                context.SelectedItemId,
                isTruncated,
                totalItems,
                includedItems,
                data),
            WebJson);

    private static Result<NormalizedReportAnalysisContext> Failure() =>
        Result.Failure<NormalizedReportAnalysisContext>(InvalidContext);

    private sealed record ReportAnalysisEnvelope(
        string ReportType,
        JsonElement Filters,
        int? SelectedItemId,
        bool IsTruncated,
        int TotalItems,
        int IncludedItems,
        JsonElement Data);
}
