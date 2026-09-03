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
    private readonly SalesReportToolAdapter _sales;
    private readonly FinanceReportToolAdapter _finance;
    private readonly InventoryReportToolAdapter _inventory;
    private readonly AssistantReportFilterResolver _resolver;

    public AssistantReportToolDispatcher(ISender sender, IDbContext dbContext)
    {
        _revenue = new RevenueReportToolAdapter(sender);
        _sales = new SalesReportToolAdapter(sender);
        _finance = new FinanceReportToolAdapter(sender);
        _inventory = new InventoryReportToolAdapter(sender);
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

        if (name is not "getRevenueSummary" and not "getRevenueBills" and not "getRevenueBreakdown"
            and not "getItemSalesDetails" and not "getCategoryPerformance" and not "getItemPerformance"
            and not "getTopSellers" and not "getTopOrderStaffByItem" and not "getIngredientConsumption"
            and not "getShiftSessions" and not "getCashDocuments"
            and not "getStockAlerts" and not "getStockLevel")
        {
            return FromPayload(
                AssistantReportToolPayload.ToolExecutionFailed(
                    "tool.not_implemented", $"Report tool is not implemented yet: {name}"),
                AiToolCallStatus.Error,
                rid);
        }

        if (name is "getStockAlerts" or "getStockLevel")
        {
            return await DispatchInventoryAsync(
                name, args!, toolResults, rid, cancellationToken);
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
            string timeBasis = name switch
            {
                "getShiftSessions" => "CashDrawerSession.ClosedAt",
                "getCashDocuments" => "Document.DocumentDate",
                "getIngredientConsumption" => "StockMovement.CreatedAt",
                "getTopOrderStaffByItem" => "Ticket.ClosedAt",
                _ => "TicketInvoice.ClosedAt",
            };
            return EmptyResult(args.Root, timeBasis, toolResults, rid);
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

        if (name == "getShiftSessions")
        {
            if (!args.TryPositiveLong("cashDrawerSessionId", out long? sessionId, out error)
                || !args.TryString("staffSearch", out string? staffSearch, out error)
                || !args.TryPage(10, 25, out int shiftPage, out int shiftPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            return await _finance.GetShiftSessionsAsync(
                scope.Filter, sessionId, staffSearch, AppliedFilters(args.Root, scope),
                shiftPage, shiftPageSize, toolResults, rid, cancellationToken);
        }

        if (name == "getCashDocuments")
        {
            if (!args.TryPositiveLong("cashDrawerSessionId", out long? sessionId, out error)
                || !args.TryEnum("direction", "", ["RECEIVE", "PAYMENT"], out string directionValue, out error)
                || !args.TryEnum("status", "ACTIVE", ["ACTIVE", "VOIDED", "ALL"], out string status, out error)
                || !args.TryPositiveLong("documentId", out long? documentId, out error)
                || !args.TryString("documentCode", out string? documentCode, out error)
                || !args.TryPositiveInt("documentTypeId", out int? documentTypeId, out error)
                || !args.TryString("documentTypeSearch", out string? documentTypeSearch, out error)
                || !args.TryString("partySearch", out string? partySearch, out error)
                || !args.TryDecimal("minAmount", out decimal? minAmount, out error)
                || !args.TryDecimal("maxAmount", out decimal? maxAmount, out error)
                || !args.TryPage(25, 50, out int documentPage, out int documentPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            if (minAmount is < 0m || maxAmount is < 0m || (minAmount.HasValue && maxAmount.HasValue && minAmount > maxAmount))
            {
                return FromPayload(
                    AssistantReportToolPayload.InvalidArguments(
                        "validation.invalid_amount_range",
                        "minAmount and maxAmount must be non-negative, and minAmount must not exceed maxAmount"),
                    AiToolCallStatus.Error,
                    rid);
            }

            AssistantFilterResolution<int> documentType = documentTypeSearch is null
                ? new AssistantFilterResolution<int>(documentTypeId, false, null)
                : await _resolver.ResolveDocumentTypeAsync(documentTypeId, documentTypeSearch, cancellationToken);
            if (documentType.Error is not null)
            {
                return FromPayload(ErrorResult(documentType.Error), AiToolCallStatus.Error, rid);
            }

            if (documentType.IsNoMatch)
            {
                return EmptyResult(args.Root, "Document.DocumentDate", toolResults, rid);
            }

            JsonObject filters = AppliedFilters(args.Root, scope);
            filters["documentTypeId"] = documentType.Value;
            filters["status"] = status;
            return await _finance.GetCashDocumentsAsync(
                DateOnly.FromDateTime(from), DateOnly.FromDateTime(to), scope.Filter.CounterId,
                sessionId, string.IsNullOrEmpty(directionValue) ? null : directionValue, status,
                documentId, documentCode, documentType.Value, partySearch, minAmount, maxAmount,
                filters, documentPage, documentPageSize, toolResults, rid, cancellationToken);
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

        if (name == "getItemSalesDetails")
        {
            if (!args.TryPositiveLong("ticketId", out long? ticketId, out error)
                || !args.TryString("ticketCode", out string? ticketCode, out error)
                || !args.TryPage(2, 5, out int itemSalesPage, out int itemSalesPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            AssistantFilterResolution<long> ticket = ticketCode is null
                ? new AssistantFilterResolution<long>(ticketId, false, null)
                : await _resolver.ResolveTicketAsync(ticketId, ticketCode, cancellationToken);
            if (ticket.Error is not null)
            {
                return FromPayload(ErrorResult(ticket.Error), AiToolCallStatus.Error, rid);
            }

            if (ticket.IsNoMatch)
            {
                return EmptyResult(args.Root, "TicketInvoice.ClosedAt", toolResults, rid);
            }

            JsonObject filters = AppliedFilters(args.Root, scope);
            filters["ticketId"] = ticket.Value;
            return await _sales.GetItemSalesDetailsAsync(
                scope.Filter, ticket.Value, filters, itemSalesPage, itemSalesPageSize,
                toolResults, rid, cancellationToken);
        }

        if (name == "getCategoryPerformance")
        {
            if (!args.TryPositiveInt("categoryId", out int? categoryId, out error)
                || !args.TryString("categorySearch", out string? categorySearch, out error)
                || !args.TryPage(25, 50, out int categoryPage, out int categoryPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            AssistantFilterResolution<int> category = categorySearch is null
                ? new AssistantFilterResolution<int>(categoryId, false, null)
                : await _resolver.ResolveCategoryAsync(categoryId, categorySearch, cancellationToken);
            if (category.Error is not null)
            {
                return FromPayload(ErrorResult(category.Error), AiToolCallStatus.Error, rid);
            }

            if (category.IsNoMatch)
            {
                return EmptyResult(args.Root, "TicketInvoice.ClosedAt", toolResults, rid);
            }

            JsonObject filters = AppliedFilters(args.Root, scope);
            filters["categoryId"] = category.Value;
            return await _sales.GetCategoryPerformanceAsync(
                scope.Filter, category.Value, filters, categoryPage, categoryPageSize,
                toolResults, rid, cancellationToken);
        }

        if (name == "getItemPerformance")
        {
            if (!args.TryPositiveInt("categoryId", out int? categoryId, out error)
                || !args.TryString("categorySearch", out string? categorySearch, out error)
                || !args.TryPositiveInt("itemId", out int? itemId, out error)
                || !TryItemTexts(args, out string? itemCode, out string? itemSearch, out error)
                || !args.TryPage(25, 50, out int itemPage, out int itemPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            AssistantFilterResolution<int> category = categorySearch is null
                ? new AssistantFilterResolution<int>(categoryId, false, null)
                : await _resolver.ResolveCategoryAsync(categoryId, categorySearch, cancellationToken);
            AssistantFilterResolution<int> item = await ResolveItemTargetAsync(
                itemId, itemCode, itemSearch, cancellationToken);
            AssistantReportToolPayloadResult? targetError = ResolutionError(category, item);
            if (targetError is not null)
            {
                return FromPayload(targetError, AiToolCallStatus.Error, rid);
            }

            if (category.IsNoMatch || item.IsNoMatch)
            {
                return EmptyResult(args.Root, "TicketInvoice.ClosedAt", toolResults, rid);
            }

            ReportFilter itemFilter = scope.Filter with { CategoryId = category.Value };
            JsonObject filters = AppliedFilters(args.Root, scope);
            filters["categoryId"] = category.Value;
            filters["itemId"] = item.Value;
            return await _sales.GetItemPerformanceAsync(
                itemFilter, item.Value, filters, itemPage, itemPageSize,
                toolResults, rid, cancellationToken);
        }

        if (name == "getTopSellers")
        {
            if (!args.TryBoundedInt("topN", 10, 1, 50, out int topN, out error)
                || !args.TryEnum("by", "REVENUE", ["REVENUE", "QUANTITY"], out string by, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            return await _sales.GetTopSellersAsync(
                scope.Filter, topN, by, AppliedFilters(args.Root, scope),
                toolResults, rid, cancellationToken);
        }

        if (name == "getTopOrderStaffByItem")
        {
            if (!args.TryPositiveInt("itemId", out int? itemId, out error)
                || !TryItemTexts(args, out string? itemCode, out string? itemSearch, out error)
                || !args.TryPage(5, 10, out int staffPage, out int staffPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            AssistantFilterResolution<int> item = await ResolveItemTargetAsync(
                itemId, itemCode, itemSearch, cancellationToken);
            if (item.Error is not null)
            {
                return FromPayload(ErrorResult(item.Error), AiToolCallStatus.Error, rid);
            }

            if (item.IsNoMatch)
            {
                return EmptyResult(args.Root, "Ticket.ClosedAt", toolResults, rid);
            }

            JsonObject filters = AppliedFilters(args.Root, scope);
            filters["itemId"] = item.Value;
            return await _sales.GetTopOrderStaffAsync(
                scope.Filter, item.Value, itemCode ?? itemSearch, filters, staffPage, staffPageSize,
                toolResults, rid, cancellationToken);
        }

        if (name == "getIngredientConsumption")
        {
            if (!args.TryPositiveInt("itemId", out int? itemId, out error)
                || !TryItemTexts(args, out string? itemCode, out string? itemSearch, out error)
                || !args.TryPage(25, 50, out int consumptionPage, out int consumptionPageSize, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            AssistantFilterResolution<int> item = await ResolveItemTargetAsync(
                itemId, itemCode, itemSearch, cancellationToken);
            if (item.Error is not null)
            {
                return FromPayload(ErrorResult(item.Error), AiToolCallStatus.Error, rid);
            }

            if (item.IsNoMatch)
            {
                return EmptyResult(args.Root, "StockMovement.CreatedAt", toolResults, rid);
            }

            ReportFilter restaurantWide = scope.Filter with
            {
                CounterId = null,
                AreaId = null,
                ShiftId = null,
                CategoryId = null,
            };
            JsonObject filters = AppliedFilters(args.Root, scope);
            filters["itemId"] = item.Value;
            filters.Remove("counterId");
            filters.Remove("areaId");
            filters.Remove("shiftId");
            return await _sales.GetIngredientConsumptionAsync(
                restaurantWide, item.Value, filters, consumptionPage, consumptionPageSize,
                toolResults, rid, cancellationToken);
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

    private async Task<AssistantToolExecution> DispatchInventoryAsync(
        string name,
        AssistantReportToolArguments args,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        if (!args.TryPositiveInt("itemId", out int? itemId, out AssistantReportToolPayloadResult? error)
            || !TryItemTexts(args, out string? itemCode, out string? itemSearch, out error)
            || !args.TryPage(25, 50, out int pageNumber, out int pageSize, out error))
        {
            return FromPayload(error!, AiToolCallStatus.Error, rid);
        }

        AssistantFilterResolution<int> item = await ResolveItemTargetAsync(
            itemId, itemCode, itemSearch, cancellationToken);
        if (item.Error is not null)
        {
            return FromPayload(ErrorResult(item.Error), AiToolCallStatus.Error, rid);
        }

        if (item.IsNoMatch)
        {
            return EmptyResult(args.Root, "Current inventory snapshot", toolResults, rid, DateTime.UtcNow);
        }

        JsonObject filters = JsonNode.Parse(args.Root.GetRawText())!.AsObject();
        filters["itemId"] = item.Value;
        string? handlerSearch = itemCode ?? itemSearch;
        if (name == "getStockAlerts")
        {
            if (!args.TryEnum("stockStatus", "", ["NEGATIVE", "LOW", "OK"], out string stockStatus, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, rid);
            }

            return await _inventory.GetStockAlertsAsync(
                item.Value, handlerSearch, string.IsNullOrEmpty(stockStatus) ? null : stockStatus,
                filters, pageNumber, pageSize, toolResults, rid, cancellationToken);
        }

        if (!args.TryBool("lowOnly", false, out bool lowOnly, out error))
        {
            return FromPayload(error!, AiToolCallStatus.Error, rid);
        }

        return await _inventory.GetStockLevelAsync(
            item.Value, handlerSearch, lowOnly, filters,
            pageNumber, pageSize, toolResults, rid, cancellationToken);
    }

    private static JsonObject AppliedFilters(JsonElement root, ResolvedScope scope)
    {
        JsonObject applied = JsonNode.Parse(root.GetRawText())!.AsObject();
        applied["counterId"] = scope.Filter.CounterId;
        applied["areaId"] = scope.Filter.AreaId;
        applied["shiftId"] = scope.Filter.ShiftId;
        return applied;
    }

    private static bool TryItemTexts(
        AssistantReportToolArguments args,
        out string? itemCode,
        out string? itemSearch,
        out AssistantReportToolPayloadResult? error)
    {
        itemCode = null;
        itemSearch = null;
        if (!args.TryString("itemCode", out itemCode, out error))
        {
            return false;
        }

        return args.TryString("itemSearch", out itemSearch, out error);
    }

    private async Task<AssistantFilterResolution<int>> ResolveItemTargetAsync(
        int? exactId,
        string? itemCode,
        string? itemSearch,
        CancellationToken cancellationToken)
    {
        string? primaryText = itemCode ?? itemSearch;
        AssistantFilterResolution<int> primary = primaryText is null
            ? new AssistantFilterResolution<int>(exactId, false, null)
            : await _resolver.ResolveItemAsync(exactId, primaryText, cancellationToken);

        if (primary.Error is not null || primary.IsNoMatch || itemCode is null || itemSearch is null)
        {
            return primary;
        }

        return await _resolver.ResolveItemAsync(primary.Value, itemSearch, cancellationToken);
    }

    private static AssistantReportToolPayloadResult? ResolutionError(
        params AssistantFilterResolution<int>[] resolutions)
    {
        AssistantReportToolPayloadError? error = resolutions
            .Select(resolution => resolution.Error)
            .FirstOrDefault(candidate => candidate is not null);
        return error is null ? null : ErrorResult(error);
    }

    private static AssistantToolExecution EmptyResult(
        JsonElement filters,
        string timeBasis,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        DateTime? asOf = null)
    {
        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filters, timeBasis, asOf,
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
