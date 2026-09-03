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
using Rpom.Application.Reports;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;
using Rpom.Infrastructure.Ai.Chat.ReportTools;

namespace Rpom.Infrastructure.Ai.Chat;

/// <summary>Authorizes, validates, and dispatches read-only assistant tools.</summary>
internal sealed class AssistantToolDispatcher(ISender sender, IEmbeddingService embedding, IDbContext db)
{
    private readonly AssistantReportToolDispatcher _reportDispatcher = new(sender, db);

    private static readonly IReadOnlyDictionary<string, string> RequiredPermissions =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["getTicketOperations"] = Permissions.ReportRevenue,
            ["getPaymentOperations"] = Permissions.ReportRevenue,
            ["getCartOperations"] = Permissions.ReportItemConsumption,
            ["getOrderItemOperations"] = Permissions.ReportItemConsumption,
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
        if (_reportDispatcher.CanHandle(name))
        {
            return await _reportDispatcher.DispatchAsync(
                name, argsJson, effectivePermissions, toolResults, rid, ct);
        }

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

    private static AssistantToolExecution QueryFailure(Error error, int rid)
    {
        AssistantToolPayloadResult payload = AssistantToolPayload.QueryFailure(error);
        return FromPayload(payload, AiToolCallStatus.Error, error.Description, rid);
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
