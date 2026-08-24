using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Reports;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Ai.SalesOperations.GetOrderItemOperations;

public static class GetOrderItemOperations
{
    private const string InvalidArgumentsCode = "SalesOperations.InvalidArguments";

    public sealed record Query(
        ReportFilter Filter,
        long? TicketId = null,
        int? ItemId = null,
        int? StaffAccountId = null,
        int? KitchenStationId = null,
        string? TicketStatus = null,
        string? OrderItemStatus = null,
        int Limit = 25) : IQuery<Response>;

    public sealed record Response(
        Summary Summary,
        Breakdowns Breakdowns,
        IReadOnlyList<Row> Rows,
        int ReturnedCount,
        int TotalCount,
        bool IsTruncated);

    public sealed record Summary(
        string DateBasis,
        int TotalLines,
        int TotalOrders,
        decimal TotalQuantity,
        int PendingCount,
        int ProcessingCount,
        int ReadyCount,
        int DoneCount,
        int CancelledCount,
        int RushedCount,
        int EverMarkedLateCount,
        int CompletedLateCount);

    public sealed record Breakdowns(
        IReadOnlyList<StatusBreakdown> ByStatus,
        IReadOnlyList<ItemBreakdown> ByItem,
        IReadOnlyList<StaffBreakdown> ByOrderingStaff,
        IReadOnlyList<KitchenStationBreakdown> ByKitchenStation);

    public sealed record StatusBreakdown(string Status, int LineCount, decimal Quantity);

    public sealed record ItemBreakdown(
        int? ItemId,
        string ItemCode,
        string ItemName,
        string UomCode,
        int LineCount,
        decimal Quantity);

    public sealed record StaffBreakdown(int? StaffAccountId, string StaffName, int LineCount, decimal Quantity);

    public sealed record KitchenStationBreakdown(int? KitchenStationId, string KitchenStationCode, string KitchenStationName, int LineCount, decimal Quantity);

    public sealed record Row(
        long OrderItemId,
        long TicketId,
        string TicketCode,
        string TicketStatus,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        long OrderId,
        short OrderNumber,
        string OrderStatus,
        int? OrderingStaffAccountId,
        string? OrderingStaffName,
        int ItemId,
        string ItemCode,
        string ItemName,
        string UomCode,
        decimal Quantity,
        string Status,
        DateTime SentAt,
        DateTime? StartCookAt,
        DateTime? ReadyAt,
        DateTime? DoneAt,
        DateTime? CancelledAt,
        int? KitchenStationId,
        string? KitchenStationCode,
        string? KitchenStationName,
        bool IsRushed,
        bool IsLate,
        int? LateMinutes,
        int? CancellationReasonId,
        string? CancellationReasonCode,
        string? CancellationReasonName,
        string? CancellationNote,
        long? OriginalOrderItemId,
        bool IsRefund,
        string? Notes,
        string OrderItemDetailSummary);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query query, CancellationToken ct)
        {
            Result<ValidatedFilters> validation = Validate(query);
            if (validation.IsFailure)
            {
                return Result.Failure<Response>(validation.Error);
            }

            DateTime now = DateTime.UtcNow;
            DateTime from = query.Filter.ResolveFrom(now);
            DateTime to = query.Filter.ResolveTo(now);
            if (from > to)
            {
                return InvalidArguments("fromDate must be on or before toDate");
            }

            IQueryable<OrderItem> orderItems = db.OrderItems.AsNoTracking()
                .Where(orderItem => orderItem.SentAt >= from && orderItem.SentAt <= to);

            if (query.Filter.CounterId.HasValue)
            {
                orderItems = orderItems.Where(orderItem => orderItem.Ticket.CounterId == query.Filter.CounterId.Value);
            }

            if (query.Filter.AreaId.HasValue)
            {
                orderItems = orderItems.Where(orderItem => orderItem.Ticket.AreaId == query.Filter.AreaId.Value);
            }

            if (query.TicketId.HasValue)
            {
                orderItems = orderItems.Where(orderItem => orderItem.TicketId == query.TicketId.Value);
            }

            if (query.ItemId.HasValue)
            {
                orderItems = orderItems.Where(orderItem => orderItem.ItemId == query.ItemId.Value);
            }

            if (query.StaffAccountId.HasValue)
            {
                orderItems = orderItems.Where(orderItem => orderItem.Order.CreatedByStaffId == query.StaffAccountId.Value);
            }

            if (query.KitchenStationId.HasValue)
            {
                orderItems = orderItems.Where(orderItem => orderItem.KitchenStationId == query.KitchenStationId.Value);
            }

            if (validation.Value.TicketStatus is not null)
            {
                orderItems = orderItems.Where(orderItem => orderItem.Ticket.Status == validation.Value.TicketStatus);
            }

            if (validation.Value.OrderItemStatus is not null)
            {
                orderItems = orderItems.Where(orderItem => orderItem.Status == validation.Value.OrderItemStatus);
            }

            List<Projection> all = await orderItems
                .Select(orderItem => new Projection(
                    orderItem.Id,
                    orderItem.TicketId,
                    orderItem.Ticket.Code,
                    orderItem.Ticket.Status,
                    orderItem.Ticket.TableId,
                    orderItem.Ticket.Table.Code,
                    orderItem.Ticket.AreaId,
                    orderItem.Ticket.Area.Name,
                    orderItem.Ticket.CounterId,
                    orderItem.Ticket.Counter.Name,
                    orderItem.OrderId,
                    orderItem.Order.OrderNumber,
                    orderItem.Order.Status,
                    orderItem.Order.CreatedByStaffId,
                    orderItem.Order.CreatedByStaff == null ? null : orderItem.Order.CreatedByStaff.FullName,
                    orderItem.ItemId,
                    orderItem.ItemCode,
                    orderItem.ItemName,
                    orderItem.UomCode,
                    orderItem.Quantity,
                    orderItem.Status,
                    orderItem.SentAt,
                    orderItem.StartCookAt,
                    orderItem.ReadyAt,
                    orderItem.DoneAt,
                    orderItem.CancelledAt,
                    orderItem.KitchenStationId,
                    orderItem.KitchenStation == null ? null : orderItem.KitchenStation.Code,
                    orderItem.KitchenStation == null ? null : orderItem.KitchenStation.Name,
                    orderItem.IsRushed,
                    orderItem.IsLate,
                    orderItem.LateMinutes,
                    orderItem.CancellationReasonId,
                    orderItem.CancellationReason == null ? null : orderItem.CancellationReason.Code,
                    orderItem.CancellationReason == null ? null : orderItem.CancellationReason.Name,
                    orderItem.CancellationNote,
                    orderItem.OriginalOrderItemId,
                    orderItem.Notes,
                    orderItem.Details
                        .OrderBy(detail => detail.ComponentType)
                        .ThenBy(detail => detail.ItemName)
                        .ThenBy(detail => detail.Id)
                        .Select(detail => new DetailProjection(detail.ComponentType, detail.ItemName, detail.Quantity, detail.ExtraPrice))
                        .ToList()))
                .ToListAsync(ct);

            List<Row> allRows = all.Select(ToRow).ToList();
            List<Row> rows = allRows
                .OrderByDescending(row => row.SentAt)
                .ThenByDescending(row => row.OrderItemId)
                .Take(query.Limit)
                .ToList();

            var summary = new Summary(
                "orderItem.sentAt",
                allRows.Count,
                allRows.Select(row => row.OrderId).Distinct().Count(),
                allRows.Sum(row => row.Quantity),
                allRows.Count(row => row.Status == OrderItemStatus.Pending),
                allRows.Count(row => row.Status == OrderItemStatus.Processing),
                allRows.Count(row => row.Status == OrderItemStatus.Ready),
                allRows.Count(row => row.Status == OrderItemStatus.Done),
                allRows.Count(row => row.Status == OrderItemStatus.Cancelled),
                allRows.Count(row => row.IsRushed),
                allRows.Count(row => row.IsLate),
                allRows.Count(row => row.Status == OrderItemStatus.Done && row.LateMinutes > 0));

            var breakdowns = new Breakdowns(
                BuildStatusBreakdowns(allRows),
                BuildItemBreakdowns(allRows),
                BuildStaffBreakdowns(allRows),
                BuildKitchenStationBreakdowns(allRows));

            return Result.Success(new Response(summary, breakdowns, rows, rows.Count, allRows.Count, allRows.Count > rows.Count));
        }

        private static Result<ValidatedFilters> Validate(Query query)
        {
            if (query.Limit is < 1 or > 200)
            {
                return Result.Failure<ValidatedFilters>(new Error(InvalidArgumentsCode, "limit must be between 1 and 200", ErrorType.Validation));
            }

            Result<string?> ticketStatus = NormalizeTicketStatus(query.TicketStatus);
            if (ticketStatus.IsFailure)
            {
                return Result.Failure<ValidatedFilters>(ticketStatus.Error);
            }

            Result<string?> orderItemStatus = NormalizeOrderItemStatus(query.OrderItemStatus);
            if (orderItemStatus.IsFailure)
            {
                return Result.Failure<ValidatedFilters>(orderItemStatus.Error);
            }

            return Result.Success(new ValidatedFilters(ticketStatus.Value, orderItemStatus.Value));
        }

        private static Result<string?> NormalizeTicketStatus(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Result.Success<string?>(null);
            }

            string status = value.Trim().ToUpperInvariant();
            return status is TicketStatus.Open or TicketStatus.Closed or TicketStatus.Cancelled
                ? Result.Success<string?>(status)
                : Result.Failure<string?>(new Error(InvalidArgumentsCode, "ticketStatus must be OPEN, CLOSED, or CANCELLED", ErrorType.Validation));
        }

        private static Result<string?> NormalizeOrderItemStatus(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Result.Success<string?>(null);
            }

            string status = value.Trim().ToUpperInvariant();
            return status is OrderItemStatus.Pending or OrderItemStatus.Processing or OrderItemStatus.Ready or OrderItemStatus.Done or OrderItemStatus.Cancelled
                ? Result.Success<string?>(status)
                : Result.Failure<string?>(new Error(InvalidArgumentsCode, "orderItemStatus must be PENDING, PROCESSING, READY, DONE, or CANCELLED", ErrorType.Validation));
        }

        private static Result<Response> InvalidArguments(string description) =>
            Result.Failure<Response>(new Error(InvalidArgumentsCode, description, ErrorType.Validation));

        private static Row ToRow(Projection orderItem) => new(
            orderItem.OrderItemId,
            orderItem.TicketId,
            orderItem.TicketCode,
            orderItem.TicketStatus,
            orderItem.TableId,
            orderItem.TableCode,
            orderItem.AreaId,
            orderItem.AreaName,
            orderItem.CounterId,
            orderItem.CounterName,
            orderItem.OrderId,
            orderItem.OrderNumber,
            orderItem.OrderStatus,
            orderItem.OrderingStaffAccountId,
            orderItem.OrderingStaffName,
            orderItem.ItemId,
            orderItem.ItemCode,
            orderItem.ItemName,
            orderItem.UomCode,
            orderItem.Quantity,
            orderItem.Status,
            orderItem.SentAt,
            orderItem.StartCookAt,
            orderItem.ReadyAt,
            orderItem.DoneAt,
            orderItem.CancelledAt,
            orderItem.KitchenStationId,
            orderItem.KitchenStationCode,
            orderItem.KitchenStationName,
            orderItem.IsRushed,
            orderItem.IsLate,
            orderItem.LateMinutes,
            orderItem.CancellationReasonId,
            orderItem.CancellationReasonCode,
            orderItem.CancellationReasonName,
            orderItem.CancellationNote,
            orderItem.OriginalOrderItemId,
            orderItem.Quantity < 0m,
            orderItem.Notes,
            FormatDetails(orderItem.Details));

        private static IReadOnlyList<StatusBreakdown> BuildStatusBreakdowns(IReadOnlyList<Row> rows) =>
            rows.GroupBy(row => row.Status)
                .Select(group => new StatusBreakdown(group.Key, group.Count(), group.Sum(row => row.Quantity)))
                .OrderBy(status => StatusOrder(status.Status))
                .ToList();

        private static IReadOnlyList<ItemBreakdown> BuildItemBreakdowns(IReadOnlyList<Row> rows) =>
            Cap(rows.GroupBy(row => new { row.ItemId, row.ItemCode, row.ItemName, row.UomCode })
                    .Select(group => new ItemBreakdown(group.Key.ItemId, group.Key.ItemCode, group.Key.ItemName, group.Key.UomCode, group.Count(), group.Sum(row => row.Quantity)))
                    .OrderByDescending(item => item.Quantity)
                    .ThenBy(item => item.ItemId)
                    .ThenBy(item => item.ItemCode, StringComparer.Ordinal)
                    .ThenBy(item => item.ItemName, StringComparer.Ordinal)
                    .ThenBy(item => item.UomCode, StringComparer.Ordinal)
                    .ToList(),
                other => new ItemBreakdown(null, "OTHER", "Other", string.Empty, other.Sum(item => item.LineCount), other.Sum(item => item.Quantity)));

        private static IReadOnlyList<StaffBreakdown> BuildStaffBreakdowns(IReadOnlyList<Row> rows) =>
            Cap(rows.GroupBy(row => new { row.OrderingStaffAccountId, row.OrderingStaffName })
                    .Select(group => new StaffBreakdown(group.Key.OrderingStaffAccountId, group.Key.OrderingStaffName ?? "Unassigned", group.Count(), group.Sum(row => row.Quantity)))
                    .OrderByDescending(staff => staff.Quantity)
                    .ThenBy(staff => staff.StaffAccountId ?? int.MaxValue)
                    .ThenBy(staff => staff.StaffName, StringComparer.Ordinal)
                    .ToList(),
                other => new StaffBreakdown(null, "Other", other.Sum(staff => staff.LineCount), other.Sum(staff => staff.Quantity)));

        private static IReadOnlyList<KitchenStationBreakdown> BuildKitchenStationBreakdowns(IReadOnlyList<Row> rows) =>
            Cap(rows.GroupBy(row => new { row.KitchenStationId, row.KitchenStationCode, row.KitchenStationName })
                    .Select(group => new KitchenStationBreakdown(group.Key.KitchenStationId, group.Key.KitchenStationCode ?? "UNASSIGNED", group.Key.KitchenStationName ?? "Unassigned", group.Count(), group.Sum(row => row.Quantity)))
                    .OrderByDescending(station => station.Quantity)
                    .ThenBy(station => station.KitchenStationId ?? int.MaxValue)
                    .ThenBy(station => station.KitchenStationCode, StringComparer.Ordinal)
                    .ThenBy(station => station.KitchenStationName, StringComparer.Ordinal)
                    .ToList(),
                other => new KitchenStationBreakdown(null, "OTHER", "Other", other.Sum(station => station.LineCount), other.Sum(station => station.Quantity)));

        private static IReadOnlyList<T> Cap<T>(List<T> values, Func<IEnumerable<T>, T> otherFactory)
        {
            if (values.Count <= 20)
            {
                return values;
            }

            List<T> top = values.Take(20).ToList();
            top.Add(otherFactory(values.Skip(20)));
            return top;
        }

        private static int StatusOrder(string status) => status switch
        {
            OrderItemStatus.Pending => 0,
            OrderItemStatus.Processing => 1,
            OrderItemStatus.Ready => 2,
            OrderItemStatus.Done => 3,
            OrderItemStatus.Cancelled => 4,
            _ => int.MaxValue,
        };

        private static string FormatDetails(IReadOnlyList<DetailProjection> details) =>
            string.Join("; ", details.Select(detail =>
            {
                string extraPrice = detail.ExtraPrice == 0m ? string.Empty : $" (+{detail.ExtraPrice:0.###})";
                return $"{detail.ComponentType}: {detail.ItemName} x{detail.Quantity:0.###}{extraPrice}";
            }));

        private sealed record ValidatedFilters(string? TicketStatus, string? OrderItemStatus);

        private sealed record Projection(
            long OrderItemId,
            long TicketId,
            string TicketCode,
            string TicketStatus,
            int TableId,
            string TableCode,
            int AreaId,
            string AreaName,
            int CounterId,
            string CounterName,
            long OrderId,
            short OrderNumber,
            string OrderStatus,
            int? OrderingStaffAccountId,
            string? OrderingStaffName,
            int ItemId,
            string ItemCode,
            string ItemName,
            string UomCode,
            decimal Quantity,
            string Status,
            DateTime SentAt,
            DateTime? StartCookAt,
            DateTime? ReadyAt,
            DateTime? DoneAt,
            DateTime? CancelledAt,
            int? KitchenStationId,
            string? KitchenStationCode,
            string? KitchenStationName,
            bool IsRushed,
            bool IsLate,
            int? LateMinutes,
            int? CancellationReasonId,
            string? CancellationReasonCode,
            string? CancellationReasonName,
            string? CancellationNote,
            long? OriginalOrderItemId,
            string? Notes,
            IReadOnlyList<DetailProjection> Details);

        private sealed record DetailProjection(string ComponentType, string ItemName, decimal Quantity, decimal ExtraPrice);
    }
}
