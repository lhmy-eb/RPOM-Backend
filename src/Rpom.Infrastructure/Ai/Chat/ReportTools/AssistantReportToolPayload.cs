using System.Text;
using System.Text.Json;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

/// <summary>
/// Builds the bounded, report-only tool contract. Unlike the operational payload,
/// report rows are already a stable page and therefore must never be trimmed.
/// </summary>
internal static class AssistantReportToolPayload
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public static AssistantReportToolPayloadResult Create<TFilters, TSummary, TBreakdowns, TRow>(
        string resultId,
        TFilters filtersApplied,
        string timeBasis,
        DateTime? asOf,
        TSummary summary,
        TBreakdowns breakdowns,
        IReadOnlyList<TRow> rows,
        int pageNumber,
        int pageSize,
        int totalCount,
        string? requestedGroupBy = null,
        string? effectiveGroupBy = null)
    {
        if (pageNumber < 1)
        {
            return InvalidArguments(
                "validation.invalid_page_number", "pageNumber must be at least 1", "pageNumber");
        }

        if (pageSize is < 1 or > AssistantToolPayload.MaximumRowLimit)
        {
            return InvalidArguments(
                "validation.invalid_page_size", "pageSize must be between 1 and 200", "pageSize");
        }

        if (totalCount < 0)
        {
            return InvalidArguments(
                "validation.invalid_total_count", "totalCount must not be negative", "totalCount");
        }

        if (rows.Count > pageSize || rows.Count > totalCount)
        {
            return InvalidArguments(
                "validation.invalid_page", "rows must fit within pageSize and totalCount", "rows");
        }

        JsonElement[] rowElements = rows.Select(ToElement).ToArray();
        var data = new AssistantReportToolPayloadData(
            ToElement(filtersApplied),
            timeBasis,
            asOf,
            ToElement(summary),
            ToElement(breakdowns),
            ToElement(rowElements),
            pageNumber,
            pageSize,
            rowElements.Length,
            totalCount,
            (long)pageNumber * pageSize < totalCount,
            (long)pageNumber * pageSize < totalCount ? pageNumber + 1 : null,
            requestedGroupBy,
            effectiveGroupBy);

        string json = JsonSerializer.Serialize(new SuccessEnvelope(resultId, data), JsonOptions);
        if (Utf8Length(json) <= AssistantToolPayload.MaximumPayloadBytes)
        {
            return new AssistantReportToolPayloadResult(json, data, null);
        }

        if (rowElements.Length == 0 || !CanFitOneRow(resultId, data, rowElements[0]))
        {
            return PayloadTooLarge();
        }

        return PageTooLarge(Math.Max(1, pageSize / 2));
    }

    public static AssistantReportToolPayloadResult InvalidArguments(
        string code,
        string message,
        string? field = null) =>
        Failure("invalid_arguments", code, message, "VALIDATION", field: field);

    public static AssistantReportToolPayloadResult PermissionDenied(string permission) =>
        Failure(
            "permission_denied",
            permission,
            $"This tool requires {permission}",
            "AUTHORIZATION");

    public static AssistantReportToolPayloadResult QueryFailure(Error error) =>
        Failure("query_failed", error.Code, error.Description, ToToolErrorType(error.Type));

    public static AssistantReportToolPayloadResult AmbiguousFilter<TCandidate>(
        string field,
        IReadOnlyList<TCandidate> candidates) =>
        Failure(
            "ambiguous_filter",
            "filter.ambiguous",
            $"Multiple values match {field}; choose one candidate",
            "VALIDATION",
            field: field,
            candidates: ToElement(candidates));

    public static AssistantReportToolPayloadResult PageTooLarge(int suggestedPageSize) =>
        Failure(
            "page_too_large",
            "payload.page_too_large",
            "The requested page exceeds the 16 KiB payload limit; restart from page 1 with the suggested page size",
            "VALIDATION",
            suggestedPageSize: Math.Max(1, suggestedPageSize));

    public static AssistantReportToolPayloadResult PayloadTooLarge() =>
        Failure(
            "payload_too_large",
            "payload.too_large",
            "A fixed report section or one row exceeds the 16 KiB payload limit",
            "FAILURE");

    public static AssistantReportToolPayloadResult ToolExecutionFailed(string code, string message) =>
        Failure("tool_execution_failed", code, message, "FAILURE");

    private static AssistantReportToolPayloadResult Failure(
        string error,
        string code,
        string message,
        string type,
        int? suggestedPageSize = null,
        string? field = null,
        JsonElement? candidates = null)
    {
        var payload = new AssistantReportToolPayloadError(
            error,
            Limit(code),
            Limit(message),
            type,
            suggestedPageSize,
            field is null ? null : Limit(field),
            candidates);
        string json = JsonSerializer.Serialize(payload, JsonOptions);

        if (Utf8Length(json) <= AssistantToolPayload.MaximumPayloadBytes)
        {
            return new AssistantReportToolPayloadResult(json, null, payload);
        }

        var fallback = new AssistantReportToolPayloadError(
            "payload_too_large",
            "payload.too_large",
            "The report tool error exceeds the 16 KiB payload limit",
            "FAILURE");
        return new AssistantReportToolPayloadResult(
            JsonSerializer.Serialize(fallback, JsonOptions), null, fallback);
    }

    private static bool CanFitOneRow(
        string resultId,
        AssistantReportToolPayloadData original,
        JsonElement row)
    {
        AssistantReportToolPayloadData oneRow = original with
        {
            Rows = ToElement(new[] { row }),
            PageNumber = 1,
            PageSize = 1,
            ReturnedCount = 1,
            IsTruncated = original.TotalCount > 1,
            NextPageNumber = original.TotalCount > 1 ? 2 : null,
        };
        string json = JsonSerializer.Serialize(new SuccessEnvelope(resultId, oneRow), JsonOptions);
        return Utf8Length(json) <= AssistantToolPayload.MaximumPayloadBytes;
    }

    private static int Utf8Length(string value) => Encoding.UTF8.GetByteCount(value);

    private static string Limit(string value) =>
        value.Length <= 2_000 ? value : value[..2_000];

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

    private sealed record SuccessEnvelope(string ResultId, AssistantReportToolPayloadData Data);
}

internal sealed record AssistantReportToolPayloadData(
    JsonElement FiltersApplied,
    string TimeBasis,
    DateTime? AsOf,
    JsonElement Summary,
    JsonElement Breakdowns,
    JsonElement Rows,
    int PageNumber,
    int PageSize,
    int ReturnedCount,
    int TotalCount,
    bool IsTruncated,
    int? NextPageNumber,
    string? RequestedGroupBy,
    string? EffectiveGroupBy);

internal sealed record AssistantReportToolPayloadError(
    string Error,
    string Code,
    string Message,
    string Type,
    int? SuggestedPageSize = null,
    string? Field = null,
    JsonElement? Candidates = null);

internal sealed record AssistantReportToolPayloadResult(
    string Json,
    AssistantReportToolPayloadData? Data,
    AssistantReportToolPayloadError? Error);
