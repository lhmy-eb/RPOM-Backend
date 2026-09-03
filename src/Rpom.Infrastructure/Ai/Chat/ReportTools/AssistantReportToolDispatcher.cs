using System.Text.Json;
using System.Text.Json.Nodes;
using MediatR;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Reports;
using Rpom.Domain.Ai;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

/// <summary>Authorizes and dispatches the report-only assistant catalog.</summary>
internal sealed class AssistantReportToolDispatcher
{
    private readonly RevenueReportToolAdapter _revenue;
    private readonly AssistantReportFilterResolver _resolver;

    public AssistantReportToolDispatcher(ISender sender, IDbContext dbContext)
    {
        _revenue = new RevenueReportToolAdapter(sender);
        _resolver = new AssistantReportFilterResolver(dbContext);
    }

    internal bool CanHandle(string name) => AssistantReportTools.Names.Contains(name);

    internal async Task<AssistantToolExecution> DispatchAsync(
        string name,
        string argsJson,
        IReadOnlySet<string> permissions,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        if (!AssistantReportTools.RequiredPermissions.TryGetValue(name, out string? permission))
        {
            return FromPayload(
                AssistantReportToolPayload.InvalidArguments("tool.unknown", $"Unknown report tool: {name}"),
                AiToolCallStatus.Error,
                rid);
        }

        // Authorization deliberately precedes JSON parsing and filter resolution.
        if (!permissions.Contains(permission))
        {
            return FromPayload(
                AssistantReportToolPayload.PermissionDenied(permission),
                AiToolCallStatus.RejectedPermission,
                rid);
        }

        if (!AssistantReportToolArguments.TryParse(argsJson, out AssistantReportToolArguments? args, out AssistantReportToolPayloadResult? parseError))
        {
            return FromPayload(parseError!, AiToolCallStatus.Error, rid);
        }

        if (name is not "getRevenueSummary" and not "getRevenueBills" and not "getRevenueBreakdown")
        {
            return FromPayload(
                AssistantReportToolPayload.ToolExecutionFailed(
                    "tool.not_implemented", $"Report tool is not implemented yet: {name}"),
                AiToolCallStatus.Error,
                rid);
        }

        if (!args!.TryRequiredDateRange("fromDate", "toDate", out DateTime from, out DateTime to, out AssistantReportToolPayloadResult? error))
        {
            return FromPayload(error!, AiToolCallStatus.Error, rid);
        }

        ScopeResolution scopeResolution = await ResolveScopeAsync(args, from, to, cancellationToken);
        if (scopeResolution.Error is not null)
        {
            return FromPayload(scopeResolution.Error, AiToolCallStatus.Error, rid);
        }

        ResolvedScope scope = scopeResolution.Scope!;

        if (scope.IsNoMatch)
        {
            return EmptyResult(args.Root, "TicketInvoice.ClosedAt", toolResults, rid);
        }

        if (name == "getRevenueSummary")
        {
            if (!args.TryOptionalDateRange(
                    "compareFromDate", "compareToDate",
                    out DateTime? compareFrom, out DateTime? compareTo, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            ReportFilter? comparison = compareFrom.HasValue
                ? scope.Filter with { FromDate = compareFrom, ToDate = compareTo }
                : null;
            return await _revenue.GetSummaryAsync(
                scope.Filter, comparison, AppliedFilters(args.Root, scope),
                toolResults, rid, cancellationToken);
        }

        if (name == "getRevenueBreakdown")
        {
            if (!args.TryEnum(
                    "seriesType", "BREAKDOWN", ["BREAKDOWN", "CURRENT_VS_PREVIOUS"],
                    out string seriesType, out error)
                || !args.TryEnum(
                    "groupBy", "AUTO", ["AUTO", "DAY", "HOUR", "COUNTER", "AREA", "SHIFT", "WEEK", "MONTH", "YEAR"],
                    out string groupBy, out error)
                || !args.TryPage(25, 50, out int breakdownPage, out int breakdownPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            bool validCombination = seriesType == "BREAKDOWN"
                ? groupBy is "AUTO" or "DAY" or "HOUR" or "COUNTER" or "AREA" or "SHIFT"
                : groupBy is "AUTO" or "DAY" or "WEEK" or "MONTH" or "YEAR";
            if (!validCombination)
            {
                return FromPayload(
                    AssistantReportToolPayload.InvalidArguments(
                        "validation.invalid_grouping",
                        $"{groupBy} is not valid for {seriesType}",
                        "groupBy"),
                    AiToolCallStatus.Error,
                    rid);
            }

            if (groupBy == "AUTO" && breakdownPage != 1)
            {
                return FromPayload(
                    AssistantReportToolPayload.InvalidArguments(
                        "validation.invalid_page_number", "AUTO grouping always uses pageNumber 1", "pageNumber"),
                    AiToolCallStatus.Error,
                    rid);
            }

            return await _revenue.GetBreakdownAsync(
                scope.Filter, AppliedFilters(args.Root, scope), seriesType, groupBy,
                breakdownPage, breakdownPageSize, toolResults, rid, cancellationToken);
        }

        if (!args.TryPage(10, 25, out int pageNumber, out int pageSize, out error))
        {
            return FromPayload(error!, AiToolCallStatus.Error, rid);
        }

        return await _revenue.GetBillsAsync(
            scope.Filter, AppliedFilters(args.Root, scope), pageNumber, pageSize,
            toolResults, rid, cancellationToken);
    }

    private async Task<ScopeResolution> ResolveScopeAsync(
        AssistantReportToolArguments args,
        DateTime from,
        DateTime to,
        CancellationToken cancellationToken)
    {
        if (!args.TryPositiveInt("counterId", out int? counterId, out AssistantReportToolPayloadResult? error)
            || !args.TryString("counterSearch", out string? counterSearch, out error)
            || !args.TryPositiveInt("areaId", out int? areaId, out error)
            || !args.TryString("areaSearch", out string? areaSearch, out error)
            || !args.TryPositiveInt("shiftId", out int? shiftId, out error)
            || !args.TryString("shiftSearch", out string? shiftSearch, out error))
        {
            return new ScopeResolution(null, error);
        }

        AssistantFilterResolution<int> counter = counterSearch is null
            ? new AssistantFilterResolution<int>(counterId, false, null)
            : await _resolver.ResolveCounterAsync(counterId, counterSearch, cancellationToken);
        if (counter.Error is not null)
        {
            return new ScopeResolution(null, ErrorResult(counter.Error));
        }

        AssistantFilterResolution<int> area = areaSearch is null
            ? new AssistantFilterResolution<int>(areaId, false, null)
            : await _resolver.ResolveAreaAsync(areaId, areaSearch, cancellationToken);
        if (area.Error is not null)
        {
            return new ScopeResolution(null, ErrorResult(area.Error));
        }

        AssistantFilterResolution<int> shift = shiftSearch is null
            ? new AssistantFilterResolution<int>(shiftId, false, null)
            : await _resolver.ResolveShiftAsync(shiftId, shiftSearch, cancellationToken);
        if (shift.Error is not null)
        {
            return new ScopeResolution(null, ErrorResult(shift.Error));
        }

        return new ScopeResolution(
            new ResolvedScope(
                new ReportFilter(from, to, counter.Value, area.Value, shift.Value, null),
                counter.IsNoMatch || area.IsNoMatch || shift.IsNoMatch),
            null);
    }

    private static JsonObject AppliedFilters(JsonElement root, ResolvedScope scope)
    {
        JsonObject applied = JsonNode.Parse(root.GetRawText())!.AsObject();
        applied["counterId"] = scope.Filter.CounterId;
        applied["areaId"] = scope.Filter.AreaId;
        applied["shiftId"] = scope.Filter.ShiftId;
        return applied;
    }

    private static AssistantToolExecution EmptyResult(
        JsonElement filters,
        string timeBasis,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filters, timeBasis, null,
            new { noMatchingFilter = true }, new { }, Array.Empty<object>(), 1, 1, 0);
        if (payload.Error is not null)
        {
            return FromPayload(payload, AiToolCallStatus.Error, rid);
        }

        int nextRid = rid + 1;
        toolResults[$"r{nextRid}"] = JsonDocument.Parse(payload.Json)
            .RootElement.GetProperty("data").Clone();
        return new AssistantToolExecution(payload.Json, AiToolCallStatus.Success, null, nextRid);
    }

    private static AssistantReportToolPayloadResult ErrorResult(AssistantReportToolPayloadError error) =>
        new(JsonSerializer.Serialize(error, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        }), null, error);

    private static AssistantToolExecution FromPayload(
        AssistantReportToolPayloadResult payload,
        string status,
        int rid) =>
        new(
            payload.Json,
            status,
            AssistantToolDispatcher.BoundErrorMessage(payload.Error?.Message),
            rid);

    private sealed record ResolvedScope(ReportFilter Filter, bool IsNoMatch);
    private sealed record ScopeResolution(
        ResolvedScope? Scope,
        AssistantReportToolPayloadResult? Error);
}
