using System.Text.Json;
using MediatR;
using Rpom.Application.Inventory.GetStockDashboard;
using Rpom.Application.Reports.StockAlertReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

internal sealed class InventoryReportToolAdapter(ISender sender)
{
    public async Task<AssistantToolExecution> GetStockAlertsAsync<TFilters>(
        int? itemId,
        string? itemSearch,
        string? stockStatus,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        bool? lowStock = stockStatus is "LOW" or "NEGATIVE" ? true : null;
        Result<IReadOnlyList<StockAlertReport.Response>> result = await sender.Send(
            new StockAlertReport.Query(itemSearch, lowStock), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IEnumerable<StockAlertReport.Response> filtered = result.Value;
        if (itemId.HasValue)
        {
            filtered = filtered.Where(row => row.ItemId == itemId.Value);
        }

        if (stockStatus is not null)
        {
            filtered = filtered.Where(row => row.Status == stockStatus);
        }

        return Paged(filtered.ToArray(), filtersApplied, pageNumber, pageSize, toolResults, rid);
    }

    public async Task<AssistantToolExecution> GetStockLevelAsync<TFilters>(
        int? itemId,
        string? itemSearch,
        bool lowOnly,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<GetStockDashboard.StockItem>> result = await sender.Send(
            new GetStockDashboard.Query(itemSearch, lowOnly), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IReadOnlyList<GetStockDashboard.StockItem> rows = itemId.HasValue
            ? result.Value.Where(row => row.ItemId == itemId.Value).ToArray()
            : result.Value;
        return Paged(rows, filtersApplied, pageNumber, pageSize, toolResults, rid);
    }

    private static AssistantToolExecution Paged<TRow, TFilters>(
        IReadOnlyList<TRow> rows,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        long offset = (long)(pageNumber - 1) * pageSize;
        IReadOnlyList<TRow> page = offset >= rows.Count
            ? []
            : rows.Skip((int)offset).Take(pageSize).ToArray();
        AssistantReportToolPayloadResult payload = AssistantReportToolPayload.Create(
            $"r{rid + 1}", filtersApplied, "Current inventory snapshot", DateTime.UtcNow,
            new { totalCount = rows.Count }, new { }, page,
            pageNumber, pageSize, rows.Count);
        if (payload.Error is not null)
        {
            return Failure(payload, rid);
        }

        int nextRid = rid + 1;
        toolResults[$"r{nextRid}"] = JsonDocument.Parse(payload.Json)
            .RootElement.GetProperty("data").Clone();
        return new AssistantToolExecution(payload.Json, AiToolCallStatus.Success, null, nextRid);
    }

    private static AssistantToolExecution Failure(AssistantReportToolPayloadResult payload, int rid) =>
        new(payload.Json, AiToolCallStatus.Error,
            AssistantToolDispatcher.BoundErrorMessage(payload.Error?.Message), rid);
}
