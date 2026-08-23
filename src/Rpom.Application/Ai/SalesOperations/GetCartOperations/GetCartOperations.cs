using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Reports;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Ai.SalesOperations.GetCartOperations;

public static class GetCartOperations
{
    private const string InvalidArgumentsCode = "SalesOperations.InvalidArguments";

    public sealed record Query(
        ReportFilter Filter,
        long? TicketId = null,
        int? ItemId = null,
        int? StaffAccountId = null,
        short? DraftOrderNumber = null,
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
        int TotalDraftOrders,
        decimal TotalQuantity,
        decimal UnitAmount,
        decimal ChoiceAmount,
        decimal LineSubtotal,
        decimal ServiceChargeAmount,
        decimal VatAmount,
        decimal LineTotal);

    public sealed record Breakdowns(
        IReadOnlyList<ItemBreakdown> ByItem,
        IReadOnlyList<StaffBreakdown> ByStaff);

    public sealed record ItemBreakdown(
        int? ItemId,
        string ItemCode,
        string ItemName,
        string UomCode,
        int LineCount,
        decimal Quantity,
        decimal LineTotal);

    public sealed record StaffBreakdown(
        int? StaffAccountId,
        string StaffName,
        int LineCount,
        decimal Quantity,
        decimal LineTotal);

    public sealed record Row(
        long CartItemId,
        long TicketId,
        string TicketCode,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        short DraftOrderNumber,
        int? OrderingStaffAccountId,
        string? OrderingStaffName,
        int ItemId,
        string ItemCode,
        string ItemName,
        string UomCode,
        decimal Quantity,
        decimal UnitPrice,
        decimal ChoicePricePerUnit,
        decimal UnitAmount,
        decimal ChoiceAmount,
        decimal LineSubtotal,
        decimal ServiceChargeAmount,
        decimal VatAmount,
        decimal LineTotal,
        string? Notes,
        string ModifierComponentSummary,
        DateTime CreatedAt,
        DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query query, CancellationToken ct)
        {
            Result validation = Validate(query);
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

            IQueryable<CartItem> cartItems = db.CartItems.AsNoTracking()
                .Where(cartItem =>
                    cartItem.Order.Status == OrderStatus.Draft &&
                    cartItem.UpdatedAt >= from &&
                    cartItem.UpdatedAt <= to);

            if (query.Filter.CounterId.HasValue)
            {
                cartItems = cartItems.Where(cartItem => cartItem.Order.Ticket.CounterId == query.Filter.CounterId.Value);
            }

            if (query.Filter.AreaId.HasValue)
            {
                cartItems = cartItems.Where(cartItem => cartItem.Order.Ticket.AreaId == query.Filter.AreaId.Value);
            }

            if (query.TicketId.HasValue)
            {
                cartItems = cartItems.Where(cartItem => cartItem.Order.TicketId == query.TicketId.Value);
            }

            if (query.ItemId.HasValue)
            {
                cartItems = cartItems.Where(cartItem => cartItem.ItemId == query.ItemId.Value);
            }

            if (query.StaffAccountId.HasValue)
            {
                cartItems = cartItems.Where(cartItem => cartItem.Order.CreatedByStaffId == query.StaffAccountId.Value);
            }

            if (query.DraftOrderNumber.HasValue)
            {
                cartItems = cartItems.Where(cartItem => cartItem.Order.OrderNumber == query.DraftOrderNumber.Value);
            }

            List<Projection> all = await cartItems
                .Select(cartItem => new Projection(
                    cartItem.Id,
                    cartItem.OrderId,
                    cartItem.Order.TicketId,
                    cartItem.Order.Ticket.Code,
                    cartItem.Order.Ticket.TableId,
                    cartItem.Order.Ticket.Table.Code,
                    cartItem.Order.Ticket.AreaId,
                    cartItem.Order.Ticket.Area.Name,
                    cartItem.Order.Ticket.CounterId,
                    cartItem.Order.Ticket.Counter.Name,
                    cartItem.Order.OrderNumber,
                    cartItem.Order.CreatedByStaffId,
                    cartItem.Order.CreatedByStaff == null ? null : cartItem.Order.CreatedByStaff.FullName,
                    cartItem.ItemId,
                    cartItem.ItemCode,
                    cartItem.ItemName,
                    cartItem.UomCode,
                    cartItem.Quantity,
                    cartItem.UnitPrice,
                    cartItem.ChoicePricePerUnit,
                    cartItem.LineSubtotal,
                    cartItem.ServiceChargeAmount,
                    cartItem.VatAmount,
                    cartItem.LineTotal,
                    cartItem.Notes,
                    cartItem.CreatedAt,
                    cartItem.UpdatedAt,
                    cartItem.Details
                        .OrderBy(detail => detail.ComponentType)
                        .ThenBy(detail => detail.ItemName)
                        .ThenBy(detail => detail.Id)
                        .Select(detail => new DetailProjection(
                            detail.ComponentType,
                            detail.ItemName,
                            detail.Quantity,
                            detail.ExtraPrice))
                        .ToList()))
                .ToListAsync(ct);

            List<Row> allRows = all.Select(ToRow).ToList();
            List<Row> rows = allRows
                .OrderByDescending(row => row.UpdatedAt)
                .ThenByDescending(row => row.CartItemId)
                .Take(query.Limit)
                .ToList();

            var summary = new Summary(
                "cartItem.updatedAt",
                allRows.Count,
                all.Select(row => row.DraftOrderId).Distinct().Count(),
                allRows.Sum(row => row.Quantity),
                allRows.Sum(row => row.UnitAmount),
                allRows.Sum(row => row.ChoiceAmount),
                allRows.Sum(row => row.LineSubtotal),
                allRows.Sum(row => row.ServiceChargeAmount),
                allRows.Sum(row => row.VatAmount),
                allRows.Sum(row => row.LineTotal));

            var breakdowns = new Breakdowns(
                BuildItemBreakdowns(allRows),
                BuildStaffBreakdowns(allRows));

            return Result.Success(new Response(
                summary,
                breakdowns,
                rows,
                rows.Count,
                allRows.Count,
                allRows.Count > rows.Count));
        }

        private static Result Validate(Query query)
        {
            if (query.Limit is < 1 or > 200)
            {
                return Result.Failure(new Error(InvalidArgumentsCode, "limit must be between 1 and 200", ErrorType.Validation));
            }

            return Result.Success();
        }

        private static Result<Response> InvalidArguments(string description) =>
            Result.Failure<Response>(new Error(InvalidArgumentsCode, description, ErrorType.Validation));

        private static Row ToRow(Projection cartItem) => new(
            cartItem.CartItemId,
            cartItem.TicketId,
            cartItem.TicketCode,
            cartItem.TableId,
            cartItem.TableCode,
            cartItem.AreaId,
            cartItem.AreaName,
            cartItem.CounterId,
            cartItem.CounterName,
            cartItem.DraftOrderNumber,
            cartItem.OrderingStaffAccountId,
            cartItem.OrderingStaffName,
            cartItem.ItemId,
            cartItem.ItemCode,
            cartItem.ItemName,
            cartItem.UomCode,
            cartItem.Quantity,
            cartItem.UnitPrice,
            cartItem.ChoicePricePerUnit,
            cartItem.Quantity * cartItem.UnitPrice,
            cartItem.Quantity * cartItem.ChoicePricePerUnit,
            cartItem.LineSubtotal,
            cartItem.ServiceChargeAmount,
            cartItem.VatAmount,
            cartItem.LineTotal,
            cartItem.Notes,
            FormatDetails(cartItem.Details),
            cartItem.CreatedAt,
            cartItem.UpdatedAt);

        private static IReadOnlyList<ItemBreakdown> BuildItemBreakdowns(IReadOnlyList<Row> rows)
        {
            List<ItemBreakdown> items = rows
                .GroupBy(row => new { row.ItemId, row.ItemCode, row.ItemName, row.UomCode })
                .Select(group => new ItemBreakdown(
                    group.Key.ItemId,
                    group.Key.ItemCode,
                    group.Key.ItemName,
                    group.Key.UomCode,
                    group.Count(),
                    group.Sum(row => row.Quantity),
                    group.Sum(row => row.LineTotal)))
                .OrderByDescending(item => item.Quantity)
                .ThenBy(item => item.ItemId)
                .ThenBy(item => item.ItemCode, StringComparer.Ordinal)
                .ThenBy(item => item.ItemName, StringComparer.Ordinal)
                .ThenBy(item => item.UomCode, StringComparer.Ordinal)
                .ToList();

            if (items.Count <= 20)
            {
                return items;
            }

            List<ItemBreakdown> top = items.Take(20).ToList();
            IEnumerable<ItemBreakdown> other = items.Skip(20);
            top.Add(new ItemBreakdown(
                null,
                "OTHER",
                "Other",
                string.Empty,
                other.Sum(item => item.LineCount),
                other.Sum(item => item.Quantity),
                other.Sum(item => item.LineTotal)));
            return top;
        }

        private static IReadOnlyList<StaffBreakdown> BuildStaffBreakdowns(IReadOnlyList<Row> rows)
        {
            List<StaffBreakdown> staff = rows
                .GroupBy(row => new { row.OrderingStaffAccountId, row.OrderingStaffName })
                .Select(group => new StaffBreakdown(
                    group.Key.OrderingStaffAccountId,
                    group.Key.OrderingStaffName ?? "Unassigned",
                    group.Count(),
                    group.Sum(row => row.Quantity),
                    group.Sum(row => row.LineTotal)))
                .OrderByDescending(member => member.Quantity)
                .ThenBy(member => member.StaffAccountId ?? int.MaxValue)
                .ToList();

            if (staff.Count <= 20)
            {
                return staff;
            }

            List<StaffBreakdown> top = staff.Take(20).ToList();
            IEnumerable<StaffBreakdown> other = staff.Skip(20);
            top.Add(new StaffBreakdown(
                null,
                "Other",
                other.Sum(member => member.LineCount),
                other.Sum(member => member.Quantity),
                other.Sum(member => member.LineTotal)));
            return top;
        }

        private static string FormatDetails(IReadOnlyList<DetailProjection> details) =>
            string.Join("; ", details.Select(detail =>
            {
                string extraPrice = detail.ExtraPrice == 0m ? string.Empty : $" (+{detail.ExtraPrice:0.###})";
                return $"{detail.ComponentType}: {detail.ItemName} x{detail.Quantity:0.###}{extraPrice}";
            }));

        private sealed record Projection(
            long CartItemId,
            long DraftOrderId,
            long TicketId,
            string TicketCode,
            int TableId,
            string TableCode,
            int AreaId,
            string AreaName,
            int CounterId,
            string CounterName,
            short DraftOrderNumber,
            int? OrderingStaffAccountId,
            string? OrderingStaffName,
            int ItemId,
            string ItemCode,
            string ItemName,
            string UomCode,
            decimal Quantity,
            decimal UnitPrice,
            decimal ChoicePricePerUnit,
            decimal LineSubtotal,
            decimal ServiceChargeAmount,
            decimal VatAmount,
            decimal LineTotal,
            string? Notes,
            DateTime CreatedAt,
            DateTime UpdatedAt,
            IReadOnlyList<DetailProjection> Details);

        private sealed record DetailProjection(
            string ComponentType,
            string ItemName,
            decimal Quantity,
            decimal ExtraPrice);
    }
}
