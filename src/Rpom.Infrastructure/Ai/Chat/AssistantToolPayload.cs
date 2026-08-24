using System.Text;
using System.Text.Json;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat;

/// <summary>Builds the bounded JSON contract returned by assistant data tools.</summary>
internal static class AssistantToolPayload
{
    internal const int DefaultRowLimit = 25;
    internal const int MaximumRowLimit = 200;
    internal const int MaximumPayloadBytes = 16 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static AssistantToolPayloadResult Create<TSummary, TBreakdowns, TRow>(
        string resultId,
        TSummary summary,
        TBreakdowns breakdowns,
        IReadOnlyList<TRow> rows,
        int totalCount,
        int? requestedLimit = null)
    {
        if (totalCount < 0)
        {
            return InvalidArguments("validation.invalid_total_count", "totalCount must not be negative");
        }

        int limit = requestedLimit ?? DefaultRowLimit;
        if (limit is < 1 or > MaximumRowLimit)
        {
            return InvalidArguments("validation.invalid_range", "limit must be between 1 and 200");
        }

        JsonElement summaryElement = ToElement(summary);
        JsonElement breakdownsElement = ToElement(breakdowns);
        JsonElement[] rowElements = rows.Select(ToElement).ToArray();
        int returnedCount = Math.Min(Math.Min(limit, rowElements.Length), totalCount);

        while (true)
        {
            JsonElement rowsElement = ToElement(rowElements.Take(returnedCount).ToArray());
            var data = new AssistantToolPayloadData(
                summaryElement,
                breakdownsElement,
                rowsElement,
                returnedCount,
                totalCount,
                totalCount > returnedCount);
            string json = JsonSerializer.Serialize(new SuccessEnvelope(resultId, data), JsonOptions);

            if (Encoding.UTF8.GetByteCount(json) <= MaximumPayloadBytes)
            {
                return new AssistantToolPayloadResult(json, data, null);
            }

            if (returnedCount == 0)
            {
                return PayloadTooLarge();
            }

            returnedCount--;
        }
    }

    public static AssistantToolPayloadResult InvalidArguments(string code, string message) =>
        Failure("invalid_arguments", code, message, "VALIDATION");

    public static AssistantToolPayloadResult PermissionDenied(string permission) =>
        Failure("permission_denied", permission, $"This tool requires {permission}", "AUTHORIZATION");

    public static AssistantToolPayloadResult QueryFailure(Error error) =>
        Failure("query_failed", error.Code, error.Description, ToToolErrorType(error.Type));

    public static AssistantToolPayloadResult UnknownTool(string toolName) =>
        Failure("unknown_tool", "tool.unknown", $"Unknown tool: {toolName}", "VALIDATION");

    public static AssistantToolPayloadResult ToolExecutionFailed(string code, string message) =>
        Failure("tool_execution_failed", code, message, "FAILURE");

    public static AssistantToolPayloadResult PayloadTooLarge() =>
        BuildFailure(
            "payload_too_large",
            "payload.too_large",
            "summary and breakdowns exceed the 16 KiB payload limit",
            "FAILURE");

    private static AssistantToolPayloadResult Failure(string error, string code, string message, string type)
    {
        AssistantToolPayloadResult result = BuildFailure(error, code, message, type);
        return Encoding.UTF8.GetByteCount(result.Json) <= MaximumPayloadBytes ? result : PayloadTooLarge();
    }

    private static AssistantToolPayloadResult BuildFailure(string error, string code, string message, string type)
    {
        var payload = new AssistantToolPayloadError(error, code, message, type);
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        return new AssistantToolPayloadResult(json, null, payload);
    }

    private static JsonElement ToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, JsonOptions);

    private static string ToToolErrorType(ErrorType type) => type switch
    {
        ErrorType.Validation => "VALIDATION",
        ErrorType.UnAuthorized => "AUTHORIZATION",
        ErrorType.NotFound => "NOT_FOUND",
        ErrorType.Conflict => "CONFLICT",
        ErrorType.Problem => "PROBLEM",
        _ => "FAILURE",
    };

    private sealed record SuccessEnvelope(string ResultId, AssistantToolPayloadData Data);
}

internal sealed record AssistantToolPayloadData(
    JsonElement Summary,
    JsonElement Breakdowns,
    JsonElement Rows,
    int ReturnedCount,
    int TotalCount,
    bool IsTruncated);

internal sealed record AssistantToolPayloadError(string Error, string Code, string Message, string Type);

internal sealed record AssistantToolPayloadResult(
    string Json,
    AssistantToolPayloadData? Data,
    AssistantToolPayloadError? Error);
