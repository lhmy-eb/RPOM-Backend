using System.Text.Json;
using MediatR;
using Rpom.Application.Reports;
using Rpom.Application.Reports.CategoryReport;
using Rpom.Application.Reports.IngredientConsumption;
using Rpom.Application.Reports.ItemReport;
using Rpom.Application.Reports.ItemSalesDetail;
using Rpom.Application.Reports.TopOrderStaffByItemReport;
using Rpom.Application.Reports.TopSellerReport;
using Rpom.Domain.Ai;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Ai.Chat.ReportTools;

internal sealed class SalesReportToolAdapter(ISender sender)
{
    public async Task<AssistantToolExecution> GetItemSalesDetailsAsync<TFilters>(
        ReportFilter filter,
        long? ticketId,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<ItemSalesDetail.Response> result = await sender.Send(
            new ItemSalesDetail.Query(filter, ticketId, pageNumber, pageSize), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        ItemSalesDetail.Response response = result.Value;
        return Complete(
            AssistantReportToolPayload.Create(
                $"r{rid + 1}", filtersApplied, "TicketInvoice.ClosedAt", null,
                response.Summary, new { }, response.Bills,
                response.PageNumber, response.PageSize, response.TotalCount),
            toolResults,
            rid);
    }

    public async Task<AssistantToolExecution> GetCategoryPerformanceAsync<TFilters>(
        ReportFilter filter,
        int? categoryId,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<CategoryReport.Response>> result = await sender.Send(
            new CategoryReport.Query(filter), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IReadOnlyList<CategoryReport.Response> rows = categoryId.HasValue
            ? result.Value.Where(row => row.CategoryId == categoryId.Value).ToArray()
            : result.Value;
        return Paged(rows, filtersApplied, "TicketInvoice.ClosedAt", pageNumber, pageSize, toolResults, rid);
    }

    public async Task<AssistantToolExecution> GetItemPerformanceAsync<TFilters>(
        ReportFilter filter,
        int? itemId,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<ItemReport.Response>> result = await sender.Send(
            new ItemReport.Query(filter), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IReadOnlyList<ItemReport.Response> rows = itemId.HasValue
            ? result.Value.Where(row => row.ItemId == itemId.Value).ToArray()
            : result.Value;
        return Paged(rows, filtersApplied, "TicketInvoice.ClosedAt", pageNumber, pageSize, toolResults, rid);
    }

    public async Task<AssistantToolExecution> GetTopSellersAsync<TFilters>(
        ReportFilter filter,
        int topN,
        string by,
        TFilters filtersApplied,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<TopSellerReport.Response>> result = await sender.Send(
            new TopSellerReport.Query(filter, topN, by.ToLowerInvariant()), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        IReadOnlyList<TopSellerReport.Response> rows = result.Value;
        return Complete(
            AssistantReportToolPayload.Create(
                $"r{rid + 1}", filtersApplied, "TicketInvoice.ClosedAt", null,
                new { totalCount = rows.Count }, new { }, rows,
                1, Math.Max(1, rows.Count), rows.Count),
            toolResults,
            rid);
    }

    public async Task<AssistantToolExecution> GetTopOrderStaffAsync<TFilters>(
        ReportFilter filter,
        int? itemId,
        string? itemSearch,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<TopOrderStaffByItemReport.Response>> result = await sender.Send(
            new TopOrderStaffByItemReport.Query(filter, itemId, itemSearch), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        return Paged(
            result.Value, filtersApplied, "Ticket.ClosedAt",
            pageNumber, pageSize, toolResults, rid);
    }

    public async Task<AssistantToolExecution> GetIngredientConsumptionAsync<TFilters>(
        ReportFilter filter,
        int? itemId,
        TFilters filtersApplied,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid,
        CancellationToken cancellationToken)
    {
        Result<IReadOnlyList<IngredientConsumption.Response>> result = await sender.Send(
            new IngredientConsumption.Query(filter, itemId), cancellationToken);
        if (result.IsFailure)
        {
            return Failure(AssistantReportToolPayload.QueryFailure(result.Error), rid);
        }

        return Paged(
            result.Value, filtersApplied, "StockMovement.CreatedAt",
            pageNumber, pageSize, toolResults, rid);
    }

    private static AssistantToolExecution Paged<TRow, TFilters>(
        IReadOnlyList<TRow> rows,
        TFilters filtersApplied,
        string timeBasis,
        int pageNumber,
        int pageSize,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
        long offset = (long)(pageNumber - 1) * pageSize;
        IReadOnlyList<TRow> page = offset >= rows.Count
            ? []
            : rows.Skip((int)offset).Take(pageSize).ToArray();
        return Complete(
            AssistantReportToolPayload.Create(
                $"r{rid + 1}", filtersApplied, timeBasis, null,
                new { totalCount = rows.Count }, new { }, page,
                pageNumber, pageSize, rows.Count),
            toolResults,
            rid);
    }

    private static AssistantToolExecution Complete(
        AssistantReportToolPayloadResult payload,
        Dictionary<string, JsonElement> toolResults,
        int rid)
    {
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
        new(
            payload.Json,
            AiToolCallStatus.Error,
            AssistantToolDispatcher.BoundErrorMessage(payload.Error?.Message),
            rid);
}
