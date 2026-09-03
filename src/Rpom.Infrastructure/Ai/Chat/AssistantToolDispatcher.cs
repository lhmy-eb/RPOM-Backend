using System.Globalization;
using System.Text;
using System.Text.Json;
using MediatR;
using Rpom.Application.Abstraction.Ai;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Access;
using Rpom.Application.Ai.SalesOperations.GetCartOperations;
using Rpom.Application.Ai.SalesOperations.GetOrderItemOperations;
using Rpom.Application.Ai.SalesOperations.GetPaymentOperations;
using Rpom.Application.Ai.SalesOperations.GetTicketOperations;
using Rpom.Application.Inventory.GetStockDashboard;
using Rpom.Application.Reports;
using Rpom.Application.Reports.IngredientConsumption;
using Rpom.Application.Reports.ItemReport;
using Rpom.Application.Reports.RevenueReport;
using Rpom.Application.Reports.ShiftReport;
using Rpom.Application.Reports.TopOrderStaffByItemReport;
using Rpom.Application.Reports.TopSellerReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat;

/// <summary>Authorizes, validates, and dispatches read-only assistant tools.</summary>
internal sealed class AssistantToolDispatcher(ISender sender, IEmbeddingService embedding, IDbContext db)
{
    private static readonly IReadOnlyDictionary<string, string> RequiredPermissions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["getSalesByPeriod"] = Permissions.ReportRevenue,
            ["compareSalesPeriods"] = Permissions.ReportRevenue,
            ["getTicketOperations"] = Permissions.ReportRevenue,
            ["getPaymentOperations"] = Permissions.ReportRevenue,
            ["getTopSellers"] = Permissions.ReportItemConsumption,
            ["analyzeItemPerformance"] = Permissions.ReportItemConsumption,
            ["getIngredientConsumption"] = Permissions.ReportItemConsumption,
            ["getTopOrderStaffByItem"] = Permissions.ReportItemConsumption,
            ["getCartOperations"] = Permissions.ReportItemConsumption,
            ["getOrderItemOperations"] = Permissions.ReportItemConsumption,
            ["getCashVariance"] = Permissions.ReportShift,
            ["getStockLevel"] = Permissions.InventoryView,
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    public async Task<AssistantToolExecution> DispatchAsync(
        string name,
        string argsJson,
        IReadOnlySet<string> effectivePermissions,
        Dictionary<string, JsonElement> toolResults,
        List<AiVisualization> visualizations,
        int rid,
        CancellationToken ct)
    {
        // Authorization intentionally precedes parsing: a caller without a business permission
        // must not learn which argument values or data shapes a tool accepts.
        if (RequiredPermissions.TryGetValue(name, out string? permission)
            && !effectivePermissions.Contains(permission))
        {
            AssistantToolPayloadResult payload = AssistantToolPayload.PermissionDenied(permission);
            return FromPayload(payload, AiToolCallStatus.RejectedPermission, payload.Error!.Message, rid);
        }

        if (!RequiredPermissions.ContainsKey(name) && name is not "explainConcept" and not "presentReport")
        {
            AssistantToolPayloadResult payload = AssistantToolPayload.UnknownTool(name);
            return FromPayload(payload, AiToolCallStatus.Error, payload.Error!.Message, rid);
        }

        if (!TryParseObject(argsJson, out JsonElement args, out AssistantToolPayloadResult? parseError))
        {
            return FromPayload(parseError!, AiToolCallStatus.Error, parseError!.Error!.Message, rid);
        }

        if (name == "getSalesByPeriod")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchSimpleAsync(
                () => sender.Send(new RevenueReport.Query(filter, "day"), ct),
                value => new
                {
                    total = value.TotalRevenue,
                    bills = value.BillCount,
                    avgPerBill = value.AverageBill,
                    daily = value.RevenueTrend.Select(point => new { day = point.Label, revenue = point.CurrentRevenue }),
                }, toolResults, rid);
        }

        if (name == "getTopSellers")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryInt(args, "topN", 10, 1, AssistantToolPayload.MaximumRowLimit, out int topN, out error)
                || !TryEnum(args, "by", "revenue", ["revenue", "quantity", "qty"], out string? by, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchSimpleAsync(
                () => sender.Send(new TopSellerReport.Query(filter, topN, by!), ct),
                value => new { items = value.Select(item => new { rank = item.Rank, itemName = item.ItemName, quantity = item.TotalQuantity, revenue = item.TotalRevenue, pct = item.PercentageOfTotal }) },
                toolResults, rid);
        }

        if (name == "analyzeItemPerformance")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchSimpleAsync(
                () => sender.Send(new ItemReport.Query(filter), ct),
                value => new { items = value.Select(item => new { itemName = item.ItemName, uom = item.UomCode, quantity = item.TotalQuantity, revenue = item.TotalRevenue, discount = item.TotalDiscount, bills = item.BillCount }) },
                toolResults, rid);
        }

        if (name == "compareSalesPeriods")
        {
            if (!TryDateRange(args, "fromA", "toA", out DateTime? fromA, out DateTime? toA, out AssistantToolPayloadResult? error)
                || !TryDateRange(args, "fromB", "toB", out DateTime? fromB, out DateTime? toB, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            Result<RevenueReport.Response> first = await sender.Send(new RevenueReport.Query(new ReportFilter(fromA, toA, null, null, null, null), "day"), ct);
            if (first.IsFailure)
            {
                return QueryFailure(first.Error, rid);
            }

            Result<RevenueReport.Response> second = await sender.Send(new RevenueReport.Query(new ReportFilter(fromB, toB, null, null, null, null), "day"), ct);
            if (second.IsFailure)
            {
                return QueryFailure(second.Error, rid);
            }

            decimal changePct = second.Value.TotalRevenue > 0m
                ? (first.Value.TotalRevenue - second.Value.TotalRevenue) / second.Value.TotalRevenue * 100m
                : 0m;
            return Success(new
            {
                periodA = new { revenue = first.Value.TotalRevenue, bills = first.Value.BillCount, avgPerBill = first.Value.AverageBill },
                periodB = new { revenue = second.Value.TotalRevenue, bills = second.Value.BillCount, avgPerBill = second.Value.AverageBill },
                changePct,
            }, toolResults, rid);
        }

        if (name == "getStockLevel")
        {
            if (!TryString(args, "search", out string? search, out AssistantToolPayloadResult? error)
                || !TryBool(args, "lowOnly", out bool? lowOnly, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchSimpleAsync(
                () => sender.Send(new GetStockDashboard.Query(search, lowOnly), ct),
                value => new { items = value.Select(item => new { itemName = item.ItemName, uom = item.BaseUomCode, currentQty = item.CurrentQty, reserved = item.ReservedQty, threshold = item.LowStockThreshold }) },
                toolResults, rid);
        }

        if (name == "getIngredientConsumption")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryNullableInt(args, "itemId", out int? itemId, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchSimpleAsync(
                () => sender.Send(new IngredientConsumption.Query(filter, itemId), ct),
                value => new { items = value.Select(item => new { ingredient = item.IngredientName, uom = item.BaseUomCode, consumed = item.TotalConsumedQty, currentStock = item.CurrentStock, percentUsed = item.PercentUsed }) },
                toolResults, rid);
        }

        if (name == "getCashVariance")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchSimpleAsync(
                () => sender.Send(new ShiftReport.Query(filter), ct),
                value => new { sessions = value.Select(item => new { counter = item.CounterName, shift = item.ShiftName, staff = item.ClosedByStaffName, openingCash = item.OpeningCash, expected = item.ExpectedClosingCash, actual = item.ActualClosingCash, variance = item.Variance, revenue = item.TotalRevenue }) },
                toolResults, rid);
        }

        if (name == "getTopOrderStaffByItem")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryNullableInt(args, "itemId", out int? itemId, out error)
                || !TryString(args, "search", out string? search, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchTopOrderStaffByItemAsync(
                () => sender.Send(new TopOrderStaffByItemReport.Query(filter, itemId, search), ct),
                toolResults,
                rid);
        }

        if (name == "getTicketOperations")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryNullableLong(args, "ticketId", out long? ticketId, out error)
                || !TryNullableInt(args, "tableId", out int? tableId, out error)
                || !TryEnum(args, "status", null, ["OPEN", "CLOSED", "CANCELLED"], out string? status, out error,
                    "status must be OPEN, CLOSED, or CANCELLED")
                || !TryInt(args, "limit", AssistantToolPayload.DefaultRowLimit, 1, AssistantToolPayload.MaximumRowLimit, out int limit, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchOperationAsync(
                () => sender.Send(new GetTicketOperations.Query(filter, ticketId, tableId, status, limit), ct),
                value => AssistantToolPayload.Create($"r{rid + 1}", value.Summary, value.Breakdowns, value.Rows, value.TotalCount, limit),
                toolResults, rid);
        }

        if (name == "getCartOperations")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryNullableLong(args, "ticketId", out long? ticketId, out error)
                || !TryNullableInt(args, "itemId", out int? itemId, out error)
                || !TryNullableInt(args, "staffAccountId", out int? staffId, out error)
                || !TryNullableShort(args, "draftOrderNumber", out short? draftOrderNumber, out error)
                || !TryInt(args, "limit", AssistantToolPayload.DefaultRowLimit, 1, AssistantToolPayload.MaximumRowLimit, out int limit, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchOperationAsync(
                () => sender.Send(new GetCartOperations.Query(filter, ticketId, itemId, staffId, draftOrderNumber, limit), ct),
                value => AssistantToolPayload.Create($"r{rid + 1}", value.Summary, value.Breakdowns, value.Rows, value.TotalCount, limit),
                toolResults, rid);
        }

        if (name == "getOrderItemOperations")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryNullableLong(args, "ticketId", out long? ticketId, out error)
                || !TryNullableInt(args, "itemId", out int? itemId, out error)
                || !TryNullableInt(args, "staffAccountId", out int? staffId, out error)
                || !TryNullableInt(args, "kitchenStationId", out int? kitchenStationId, out error)
                || !TryEnum(args, "ticketStatus", null, ["OPEN", "CLOSED", "CANCELLED"], out string? ticketStatus, out error,
                    "ticketStatus must be OPEN, CLOSED, or CANCELLED")
                || !TryEnum(args, "orderItemStatus", null, ["PENDING", "PROCESSING", "READY", "DONE", "CANCELLED"], out string? orderItemStatus, out error,
                    "orderItemStatus must be PENDING, PROCESSING, READY, DONE, or CANCELLED")
                || !TryInt(args, "limit", AssistantToolPayload.DefaultRowLimit, 1, AssistantToolPayload.MaximumRowLimit, out int limit, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchOperationAsync(
                () => sender.Send(new GetOrderItemOperations.Query(filter, ticketId, itemId, staffId, kitchenStationId, ticketStatus, orderItemStatus, limit), ct),
                value => AssistantToolPayload.Create($"r{rid + 1}", value.Summary, value.Breakdowns, value.Rows, value.TotalCount, limit),
                toolResults, rid);
        }

        if (name == "getPaymentOperations")
        {
            if (!TryReportFilter(args, out ReportFilter filter, out AssistantToolPayloadResult? error)
                || !TryNullableLong(args, "ticketId", out long? ticketId, out error)
                || !TryNullableInt(args, "processingStaffAccountId", out int? staffId, out error)
                || !TryNullableInt(args, "paymentMethodId", out int? paymentMethodId, out error)
                || !TryEnum(args, "status", null, ["PENDING", "SUCCESS", "CANCELLED", "DELETED"], out string? status, out error,
                    "status must be PENDING, SUCCESS, CANCELLED, or DELETED")
                || !TryEnum(args, "pendingExpiration", null, ["EXPIRED", "ACTIVE"], out string? pendingExpiration, out error,
                    "pendingExpiration must be EXPIRED or ACTIVE")
                || !TryInt(args, "limit", AssistantToolPayload.DefaultRowLimit, 1, AssistantToolPayload.MaximumRowLimit, out int limit, out error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            return await DispatchOperationAsync(
                () => sender.Send(new GetPaymentOperations.Query(filter, ticketId, staffId, paymentMethodId, status, pendingExpiration, limit), ct),
                value => AssistantToolPayload.Create($"r{rid + 1}", value.Summary, value.Breakdowns, value.Rows, value.TotalCount, limit),
                toolResults, rid);
        }

        if (name == "explainConcept")
        {
            if (!TryString(args, "query", out string? query, out AssistantToolPayloadResult? error))
            {
                return FromPayload(error!, AiToolCallStatus.Error, error!.Error!.Message, rid);
            }

            float[]? vector = string.IsNullOrWhiteSpace(query) ? null : await embedding.EmbedAsync(query, ct);
            if (vector is null)
            {
                return new AssistantToolExecution("""{"matches":[],"note":"Tri thức nhà hàng chưa được cấu hình hoặc câu hỏi rỗng."}""", AiToolCallStatus.Success, null, rid);
            }

            IReadOnlyList<(string SourceRef, string ChunkText)> matches = await AgentService.RetrieveKnowledgeAsync(db, vector, 4, ct);
            return NonDataSuccess(new { matches = matches.Select(match => new { source = match.SourceRef, content = match.ChunkText }) }, rid);
        }

        IReadOnlyList<AiVisualization> accepted = AgentService.BuildVisualizations(args, toolResults);
        if (accepted.Count == 0)
        {
            AssistantToolPayloadResult error = AssistantToolPayload.InvalidArguments(
                "visualization.not_renderable",
                "No visualization was rendered. For system data, call the matching data tool in this turn, " +
                "then retry presentReport with its current resultId and actual fields. " +
                "Do not tell the user that a chart was created.");
            return FromPayload(error, AiToolCallStatus.Error, error.Error!.Message, rid);
        }

        visualizations.AddRange(accepted);
        return new AssistantToolExecution(
            JsonSerializer.Serialize(new { ok = true, renderedCount = accepted.Count }, JsonOptions),
            AiToolCallStatus.Success,
            null,
            rid);
    }

    internal static string? BoundErrorMessage(string? message) =>
        string.IsNullOrEmpty(message) || message.Length <= 500 ? message : message[..500];

    private async Task<AssistantToolExecution> DispatchSimpleAsync<T>(
        Func<Task<Result<T>>> send,
        Func<T, object> buildPayload,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        Result<T> result = await send();
        if (result.IsFailure)
        {
            return QueryFailure(result.Error, rid);
        }

        return Success(buildPayload(result.Value), toolResults, rid);
    }

    private async Task<AssistantToolExecution> DispatchOperationAsync<T>(
        Func<Task<Result<T>>> send,
        Func<T, AssistantToolPayloadResult> buildPayload,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        Result<T> result = await send();
        if (result.IsFailure)
        {
            return QueryFailure(result.Error, rid);
        }

        AssistantToolPayloadResult payload = buildPayload(result.Value);
        if (payload.Error is not null)
        {
            return FromPayload(payload, AiToolCallStatus.Error, payload.Error.Message, rid);
        }

        int nextRid = rid + 1;
        toolResults[$"r{nextRid}"] = JsonDocument.Parse(payload.Json).RootElement.GetProperty("data").Clone();
        return new AssistantToolExecution(payload.Json, AiToolCallStatus.Success, null, nextRid);
    }

    private async Task<AssistantToolExecution> DispatchTopOrderStaffByItemAsync(
        Func<Task<Result<IReadOnlyList<TopOrderStaffByItemReport.Response>>>> send,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        Result<IReadOnlyList<TopOrderStaffByItemReport.Response>> result = await send();
        if (result.IsFailure)
        {
            return QueryFailure(result.Error, rid);
        }

        IReadOnlyList<TopOrderStaffByItemReport.Response> items = result.Value;
        var topItems = items.Take(10).ToList();
        var flat = new List<object>();
        foreach (TopOrderStaffByItemReport.Response item in topItems)
        {
            foreach (TopOrderStaffByItemReport.StaffRank staff in item.TopStaff)
            {
                flat.Add(new
                {
                    item.ItemId,
                    item.ItemCode,
                    item.ItemName,
                    item.UomCode,
                    ItemTotalQuantity = item.TotalQuantity,
                    rank = (int?)staff.Rank,
                    staffAccountId = (int?)staff.StaffAccountId,
                    staffName = staff.StaffName,
                    staffQuantity = staff.Quantity,
                    percentageOfItemQuantity = staff.PercentageOfItemQuantity,
                });
            }

            decimal otherQuantity = item.TotalQuantity - item.TopStaff.Sum(staff => staff.Quantity);
            if (otherQuantity != 0m)
            {
                flat.Add(new
                {
                    item.ItemId,
                    item.ItemCode,
                    item.ItemName,
                    item.UomCode,
                    ItemTotalQuantity = item.TotalQuantity,
                    rank = (int?)null,
                    staffAccountId = (int?)null,
                    staffName = "Other staff",
                    staffQuantity = otherQuantity,
                    percentageOfItemQuantity = Percent(otherQuantity, item.TotalQuantity),
                });
            }
        }

        if (items.Count > topItems.Count)
        {
            decimal otherItemsQuantity = items.Skip(topItems.Count).Sum(item => item.TotalQuantity);
            flat.Add(new
            {
                itemId = (int?)null,
                itemCode = "OTHER",
                itemName = "Other items",
                uomCode = (string?)null,
                itemTotalQuantity = otherItemsQuantity,
                rank = (int?)null,
                staffAccountId = (int?)null,
                staffName = "Other staff",
                staffQuantity = otherItemsQuantity,
                percentageOfItemQuantity = Percent(otherItemsQuantity, otherItemsQuantity),
            });
        }

        var summary = new
        {
            dateBasis = "Ticket.ClosedAt",
            totalItems = items.Count,
            totalQuantity = items.Sum(item => item.TotalQuantity),
        };
        var breakdowns = new { topStaffByItem = flat };
        AssistantToolPayloadResult payload = AssistantToolPayload.Create(
            $"r{rid + 1}", summary, breakdowns, items, items.Count, AssistantToolPayload.DefaultRowLimit);
        if (payload.Error is not null)
        {
            return FromPayload(payload, AiToolCallStatus.Error, payload.Error.Message, rid);
        }

        int nextRid = rid + 1;
        toolResults[$"r{nextRid}"] = JsonDocument.Parse(payload.Json).RootElement.GetProperty("data").Clone();
        return new AssistantToolExecution(payload.Json, AiToolCallStatus.Success, null, nextRid);
    }

    private static decimal Percent(decimal numerator, decimal denominator) => denominator == 0m
        ? 0m
        : Math.Round(numerator / denominator * 100m, 2, MidpointRounding.AwayFromZero);

    private static AssistantToolExecution QueryFailure(Error error, int rid)
    {
        AssistantToolPayloadResult payload = AssistantToolPayload.QueryFailure(error);
        return FromPayload(payload, AiToolCallStatus.Error, error.Description, rid);
    }

    private static AssistantToolExecution Success(object data, Dictionary<string, JsonElement> toolResults, int rid)
    {
        int nextRid = rid + 1;
        string resultId = $"r{nextRid}";
        string json = JsonSerializer.Serialize(new { resultId, data }, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) > AssistantToolPayload.MaximumPayloadBytes)
        {
            AssistantToolPayloadResult error = AssistantToolPayload.PayloadTooLarge();
            return FromPayload(error, AiToolCallStatus.Error, error.Error!.Message, rid);
        }

        toolResults[resultId] = JsonSerializer.SerializeToElement(data, JsonOptions);
        return new AssistantToolExecution(json, AiToolCallStatus.Success, null, nextRid);
    }

    private static AssistantToolExecution NonDataSuccess(object payload, int rid)
    {
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        if (Encoding.UTF8.GetByteCount(json) <= AssistantToolPayload.MaximumPayloadBytes)
        {
            return new AssistantToolExecution(json, AiToolCallStatus.Success, null, rid);
        }

        AssistantToolPayloadResult error = AssistantToolPayload.PayloadTooLarge();
        return FromPayload(error, AiToolCallStatus.Error, error.Error!.Message, rid);
    }

    private static AssistantToolExecution FromPayload(
        AssistantToolPayloadResult payload,
        string status,
        string? errorMessage,
        int rid) => new(payload.Json, status, BoundErrorMessage(errorMessage), rid);

    private static bool TryParseObject(string raw, out JsonElement args, out AssistantToolPayloadResult? error)
    {
        try
        {
            args = JsonDocument.Parse(string.IsNullOrWhiteSpace(raw) ? "{}" : raw).RootElement.Clone();
            if (args.ValueKind == JsonValueKind.Object)
            {
                error = null;
                return true;
            }
        }
        catch (JsonException)
        {
            // Returned below as a stable validation error.
        }

        args = default;
        error = Invalid("validation.invalid_json", "arguments must be valid JSON");
        return false;
    }

    private static bool TryReportFilter(JsonElement args, out ReportFilter filter, out AssistantToolPayloadResult? error)
    {
        if (!TryDateRange(args, "fromDate", "toDate", out DateTime? from, out DateTime? to, out error)
            || !TryNullableInt(args, "counterId", out int? counterId, out error)
            || !TryNullableInt(args, "areaId", out int? areaId, out error))
        {
            filter = default!;
            return false;
        }

        if (counterId is <= 0)
        {
            filter = default!;
            error = Invalid("validation.invalid_arguments", "counterId must be greater than 0");
            return false;
        }
        if (areaId is <= 0)
        {
            filter = default!;
            error = Invalid("validation.invalid_arguments", "areaId must be greater than 0");
            return false;
        }

        filter = new ReportFilter(from, to, counterId, areaId, null, null);
        error = null;
        return true;
    }

    private static bool TryDateRange(JsonElement args, string fromName, string toName,
        out DateTime? from, out DateTime? to, out AssistantToolPayloadResult? error)
    {
        from = null;
        to = null;
        if (!TryDate(args, fromName, out from, out error))
        {
            return false;
        }

        if (!TryDate(args, toName, out to, out error))
        {
            return false;
        }

        if (from.HasValue && to.HasValue && from > to)
        {
            error = Invalid("validation.invalid_range", $"{fromName} must be on or before {toName}");
            return false;
        }
        return true;
    }

    private static bool TryDate(JsonElement args, string property, out DateTime? value, out AssistantToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String || !DateTime.TryParseExact(
                element.GetString(), ["yyyy-MM-dd", "O"], CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTime date))
        {
            error = Invalid("validation.invalid_date", $"{property} must be an ISO date");
            return false;
        }
        value = date;
        return true;
    }

    private static bool TryString(JsonElement args, string property, out string? value, out AssistantToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            error = Invalid("validation.invalid_arguments", $"{property} must be a string");
            return false;
        }
        value = element.GetString();
        return true;
    }

    private static bool TryBool(JsonElement args, string property, out bool? value, out AssistantToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            error = Invalid("validation.invalid_arguments", $"{property} must be a boolean");
            return false;
        }
        value = element.GetBoolean();
        return true;
    }

    private static bool TryInt(JsonElement args, string property, int fallback, int minimum, int maximum,
        out int value, out AssistantToolPayloadResult? error)
    {
        value = fallback;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt32(out value) || value < minimum || value > maximum)
        {
            error = Invalid("validation.invalid_range", $"{property} must be between {minimum} and {maximum}");
            return false;
        }
        return true;
    }

    private static bool TryNullableInt(JsonElement args, string property, out int? value, out AssistantToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt32(out int parsed) || parsed <= 0)
        {
            error = Invalid("validation.invalid_arguments", $"{property} must be greater than 0");
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryNullableLong(JsonElement args, string property, out long? value, out AssistantToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt64(out long parsed) || parsed <= 0)
        {
            error = Invalid("validation.invalid_arguments", $"{property} must be greater than 0");
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryNullableShort(JsonElement args, string property, out short? value, out AssistantToolPayloadResult? error)
    {
        value = null;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (!element.TryGetInt16(out short parsed) || parsed <= 0)
        {
            error = Invalid("validation.invalid_arguments", $"{property} must be greater than 0");
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryEnum(JsonElement args, string property, string? fallback, string[] allowed,
        out string? value, out AssistantToolPayloadResult? error, string? message = null)
    {
        value = fallback;
        error = null;
        if (!args.TryGetProperty(property, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            error = Invalid("validation.invalid_arguments", message ?? $"{property} is invalid");
            return false;
        }
        string candidate = element.GetString()!.Trim();
        string? normalized = allowed.FirstOrDefault(allowedValue =>
            string.Equals(allowedValue, candidate, StringComparison.OrdinalIgnoreCase));
        if (normalized is null)
        {
            error = Invalid("validation.invalid_arguments", message ?? $"{property} is invalid");
            return false;
        }
        value = normalized;
        return true;
    }

    private static AssistantToolPayloadResult Invalid(string code, string message) =>
        AssistantToolPayload.InvalidArguments(code, message);
}

internal sealed record AssistantToolExecution(
    string OutputJson,
    string Status,
    string? ErrorMessage,
    int NextResultId);
