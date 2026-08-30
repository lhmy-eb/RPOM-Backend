using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Reports;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Ai.SalesOperations.GetTicketOperations;

public static class GetTicketOperations
{
    private const string InvalidArgumentsCode = "SalesOperations.InvalidArguments";

    public sealed record Query(
        ReportFilter Filter,
        long? TicketId = null,
        int? TableId = null,
        string? Status = null,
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
        int TotalTickets,
        int OpenTickets,
        int ClosedTickets,
        int CancelledTickets,
        decimal Subtotal,
        decimal DiscountAmount,
        decimal ServiceChargeAmount,
        decimal VatAmount,
        decimal TotalAmount,
        decimal PaidAmount,
        decimal OutstandingAmount,
        decimal RefundAmount,
        decimal ChangeAmount);

    public sealed record Breakdowns(
        IReadOnlyList<StatusBreakdown> ByStatus,
        IReadOnlyList<DailyBreakdown> ByDay);

    public sealed record StatusBreakdown(
        string Status,
        int TicketCount,
        decimal TotalAmount,
        decimal PaidAmount,
        decimal OutstandingAmount);

    public sealed record DailyBreakdown(
        DateTime Date,
        int TicketCount,
        decimal TotalAmount,
        decimal PaidAmount,
        decimal OutstandingAmount);

    public sealed record Row(
        long TicketId,
        string TicketCode,
        string Status,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        int? WaiterStaffId,
        string? WaiterStaffName,
        short GuestCount,
        DateTime OpenedAt,
        DateTime? ClosedAt,
        DateTime? CancelledAt,
        DateTime EventAt,
        decimal? ServiceDurationMinutes,
        decimal Subtotal,
        decimal DiscountAmount,
        decimal ServiceChargeAmount,
        decimal VatAmount,
        decimal TotalAmount,
        decimal PaidAmount,
        decimal OutstandingAmount,
        decimal RefundAmount,
        decimal ChangeAmount,
        int CartLineCount,
        int OrderItemCount,
        string PaymentState);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query query, CancellationToken ct)
        {
            Result<string?> validation = Validate(query);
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

            string? status = validation.Value;
            IQueryable<Ticket> tickets = db.Tickets.AsNoTracking()
                .Where(ticket =>
                    (ticket.Status == TicketStatus.Closed && ticket.ClosedAt != null && ticket.ClosedAt >= from && ticket.ClosedAt <= to) ||
                    (ticket.Status == TicketStatus.Cancelled && ticket.CancelledAt != null && ticket.CancelledAt >= from && ticket.CancelledAt <= to) ||
                    (ticket.Status != TicketStatus.Closed && ticket.Status != TicketStatus.Cancelled && ticket.OpenedAt >= from && ticket.OpenedAt <= to));

            if (query.Filter.CounterId.HasValue)
            {
                tickets = tickets.Where(ticket => ticket.CounterId == query.Filter.CounterId.Value);
            }

            if (query.Filter.AreaId.HasValue)
            {
                tickets = tickets.Where(ticket => ticket.AreaId == query.Filter.AreaId.Value);
            }

            if (query.TicketId.HasValue)
            {
                tickets = tickets.Where(ticket => ticket.Id == query.TicketId.Value);
            }

            if (query.TableId.HasValue)
            {
                tickets = tickets.Where(ticket => ticket.TableId == query.TableId.Value);
            }

            if (status is not null)
            {
                tickets = tickets.Where(ticket => ticket.Status == status);
            }

            List<Projection> all = await tickets
                .Select(ticket => new Projection(
                    ticket.Id,
                    ticket.Code,
                    ticket.Status,
                    ticket.TableId,
                    ticket.Table.Code,
                    ticket.AreaId,
                    ticket.Area.Name,
                    ticket.CounterId,
                    ticket.Counter.Name,
                    ticket.WaiterStaffId,
                    ticket.WaiterStaff == null ? null : ticket.WaiterStaff.FullName,
                    ticket.GuestCount,
                    ticket.OpenedAt,
                    ticket.ClosedAt,
                    ticket.CancelledAt,
                    ticket.Status == TicketStatus.Closed
                        ? ticket.ClosedAt ?? ticket.OpenedAt
                        : ticket.Status == TicketStatus.Cancelled
                            ? ticket.CancelledAt ?? ticket.OpenedAt
                            : ticket.OpenedAt,
                    ticket.Subtotal,
                    ticket.DiscountAmount,
                    ticket.ServiceChargeAmount,
                    ticket.VatAmount,
                    ticket.TotalAmount,
                    ticket.PaidAmount,
                    ticket.RefundAmount,
                    ticket.ChangeAmount,
                    ticket.Orders.SelectMany(order => order.CartItems).Count(),
                    ticket.Orders.SelectMany(order => order.OrderItems).Count()))
                .ToListAsync(ct);
            List<Row> allRows = all.Select(ToRow).ToList();
            int totalCount = allRows.Count;
            List<Row> rows = allRows
                .OrderByDescending(ticket => ticket.EventAt)
                .ThenByDescending(ticket => ticket.TicketId)
                .Take(query.Limit)
                .ToList();

            var summary = new Summary(
                "closedAt|cancelledAt|openedAt",
                totalCount,
                allRows.Count(ticket => ticket.Status == TicketStatus.Open),
                allRows.Count(ticket => ticket.Status == TicketStatus.Closed),
                allRows.Count(ticket => ticket.Status == TicketStatus.Cancelled),
                allRows.Sum(ticket => ticket.Subtotal),
                allRows.Sum(ticket => ticket.DiscountAmount),
                allRows.Sum(ticket => ticket.ServiceChargeAmount),
                allRows.Sum(ticket => ticket.VatAmount),
                allRows.Sum(ticket => ticket.TotalAmount),
                allRows.Sum(ticket => ticket.PaidAmount),
                allRows.Sum(ticket => ticket.OutstandingAmount),
                allRows.Sum(ticket => ticket.RefundAmount),
                allRows.Sum(ticket => ticket.ChangeAmount));

            var breakdowns = new Breakdowns(
                allRows
                    .GroupBy(ticket => ticket.Status)
                    .OrderBy(group => group.Key)
                    .Select(group => new StatusBreakdown(
                        group.Key,
                        group.Count(),
                        group.Sum(ticket => ticket.TotalAmount),
                        group.Sum(ticket => ticket.PaidAmount),
                        group.Sum(ticket => ticket.OutstandingAmount)))
                    .ToList(),
                allRows
                    // Ngày Việt Nam: EventAt là mốc UTC, .Date trên nó dồn ca đêm sang hôm trước.
                    .GroupBy(ticket => VietnamTime.Local(ticket.EventAt).Date)
                    .OrderBy(group => group.Key)
                    .Select(group => new DailyBreakdown(
                        group.Key,
                        group.Count(),
                        group.Sum(ticket => ticket.TotalAmount),
                        group.Sum(ticket => ticket.PaidAmount),
                        group.Sum(ticket => ticket.OutstandingAmount)))
                    .ToList());

            return Result.Success(new Response(
                summary,
                breakdowns,
                rows,
                rows.Count,
                totalCount,
                totalCount > rows.Count));
        }

        private static Result<string?> Validate(Query query)
        {
            if (query.Limit is < 1 or > 200)
            {
                return Result.Failure<string?>(new Error(InvalidArgumentsCode, "limit must be between 1 and 200", ErrorType.Validation));
            }

            if (string.IsNullOrWhiteSpace(query.Status))
            {
                return Result.Success<string?>(null);
            }

            string status = query.Status.Trim().ToUpperInvariant();
            if (status is not (TicketStatus.Open or TicketStatus.Closed or TicketStatus.Cancelled))
            {
                return Result.Failure<string?>(new Error(InvalidArgumentsCode, "status must be OPEN, CLOSED, or CANCELLED", ErrorType.Validation));
            }

            return Result.Success<string?>(status);
        }

        private static Result<Response> InvalidArguments(string description) =>
            Result.Failure<Response>(new Error(InvalidArgumentsCode, description, ErrorType.Validation));

        private static Row ToRow(Projection ticket)
        {
            decimal outstanding = Math.Max(0m, ticket.TotalAmount - ticket.PaidAmount);
            return new Row(
                ticket.TicketId,
                ticket.TicketCode,
                ticket.Status,
                ticket.TableId,
                ticket.TableCode,
                ticket.AreaId,
                ticket.AreaName,
                ticket.CounterId,
                ticket.CounterName,
                ticket.WaiterStaffId,
                ticket.WaiterStaffName,
                ticket.GuestCount,
                ticket.OpenedAt,
                ticket.ClosedAt,
                ticket.CancelledAt,
                ticket.EventAt,
                ticket.Status == TicketStatus.Open ? null : (decimal)(ticket.EventAt - ticket.OpenedAt).TotalMinutes,
                ticket.Subtotal,
                ticket.DiscountAmount,
                ticket.ServiceChargeAmount,
                ticket.VatAmount,
                ticket.TotalAmount,
                ticket.PaidAmount,
                outstanding,
                ticket.RefundAmount,
                ticket.ChangeAmount,
                ticket.CartLineCount,
                ticket.OrderItemCount,
                PaymentState(ticket.TotalAmount, ticket.PaidAmount));
        }

        private static string PaymentState(decimal totalAmount, decimal paidAmount) =>
            paidAmount >= totalAmount && totalAmount > 0m ? "SETTLED" :
            paidAmount > 0m ? "PARTIALLY_PAID" : "UNPAID";

        private sealed record Projection(
            long TicketId,
            string TicketCode,
            string Status,
            int TableId,
            string TableCode,
            int AreaId,
            string AreaName,
            int CounterId,
            string CounterName,
            int? WaiterStaffId,
            string? WaiterStaffName,
            short GuestCount,
            DateTime OpenedAt,
            DateTime? ClosedAt,
            DateTime? CancelledAt,
            DateTime EventAt,
            decimal Subtotal,
            decimal DiscountAmount,
            decimal ServiceChargeAmount,
            decimal VatAmount,
            decimal TotalAmount,
            decimal PaidAmount,
            decimal RefundAmount,
            decimal ChangeAmount,
            int CartLineCount,
            int OrderItemCount);
    }
}
