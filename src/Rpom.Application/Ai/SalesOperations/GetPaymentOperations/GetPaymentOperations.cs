using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Reports;
using Rpom.Application.Common;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Ai.SalesOperations.GetPaymentOperations;

public static class GetPaymentOperations
{
    private const string InvalidArgumentsCode = "SalesOperations.InvalidArguments";

    public sealed record Query(
        ReportFilter Filter,
        long? TicketId = null,
        int? ProcessingStaffAccountId = null,
        int? PaymentMethodId = null,
        string? Status = null,
        string? PendingExpiration = null,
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
        int TotalPayments,
        int SuccessCount,
        int PendingCount,
        int CancelledCount,
        int DeletedCount,
        decimal SuccessAmount,
        decimal PendingAmount,
        decimal CancelledAmount,
        decimal DeletedAmount,
        decimal TotalAmount,
        decimal TicketTotalAmount,
        decimal TicketPaidAmount,
        decimal OutstandingAmount,
        decimal TicketRefundAmount,
        decimal TicketChangeAmount);

    public sealed record Breakdowns(
        IReadOnlyList<StatusBreakdown> ByStatus,
        IReadOnlyList<MethodBreakdown> ByMethod,
        IReadOnlyList<DailyBreakdown> ByDay);

    public sealed record StatusBreakdown(string Status, int PaymentCount, decimal Amount);

    public sealed record MethodBreakdown(int PaymentMethodId, string PaymentMethodCode, string PaymentMethodName, int PaymentCount, decimal Amount);

    public sealed record DailyBreakdown(DateTime Date, int PaymentCount, decimal Amount);

    public sealed record Row(
        long PaymentDetailId,
        long TicketId,
        string TicketCode,
        string TicketStatus,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        int PaymentMethodId,
        string PaymentMethodCode,
        string PaymentMethodName,
        decimal Amount,
        string Status,
        int ProcessingStaffAccountId,
        string ProcessingStaffName,
        DateTime CreatedAt,
        DateTime? ProcessedAt,
        DateTime EventAt,
        DateTime? ExpiresAt,
        bool IsExpired,
        string? TransactionReference,
        long? ParentPaymentDetailId,
        decimal TicketTotalAmount,
        decimal TicketPaidAmount,
        decimal TicketOutstandingAmount,
        decimal TicketRefundAmount,
        decimal TicketChangeAmount);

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

            IQueryable<TicketPaymentDetail> payments = db.TicketPaymentDetails.AsNoTracking()
                .Where(payment => (payment.ProcessedAt ?? payment.CreatedAt) >= from && (payment.ProcessedAt ?? payment.CreatedAt) <= to);

            if (query.Filter.CounterId.HasValue)
            {
                payments = payments.Where(payment => payment.Ticket.CounterId == query.Filter.CounterId.Value);
            }

            if (query.Filter.AreaId.HasValue)
            {
                payments = payments.Where(payment => payment.Ticket.AreaId == query.Filter.AreaId.Value);
            }

            if (query.TicketId.HasValue)
            {
                payments = payments.Where(payment => payment.TicketId == query.TicketId.Value);
            }

            if (query.ProcessingStaffAccountId.HasValue)
            {
                payments = payments.Where(payment => payment.ProcessedByStaffId == query.ProcessingStaffAccountId.Value);
            }

            if (query.PaymentMethodId.HasValue)
            {
                payments = payments.Where(payment => payment.PaymentMethodId == query.PaymentMethodId.Value);
            }

            if (validation.Value.Status is not null)
            {
                payments = payments.Where(payment => payment.Status == validation.Value.Status);
            }

            if (validation.Value.PendingExpiration == PendingExpiration.Expired)
            {
                // A QR attempt is expired only while it remains pending and its TTL has passed;
                // terminal rows preserve their historical expiry timestamp but are not expired attempts.
                payments = payments.Where(payment => payment.Status == TicketPaymentStatus.Pending && payment.ExpiresAt != null && payment.ExpiresAt < now);
            }
            else if (validation.Value.PendingExpiration == PendingExpiration.Active)
            {
                payments = payments.Where(payment => payment.Status == TicketPaymentStatus.Pending && (payment.ExpiresAt == null || payment.ExpiresAt >= now));
            }

            List<Projection> all = await payments
                .Select(payment => new Projection(
                    payment.Id,
                    payment.TicketId,
                    payment.Ticket.Code,
                    payment.Ticket.Status,
                    payment.Ticket.TableId,
                    payment.Ticket.Table.Code,
                    payment.Ticket.AreaId,
                    payment.Ticket.Area.Name,
                    payment.Ticket.CounterId,
                    payment.Ticket.Counter.Name,
                    payment.PaymentMethodId,
                    payment.PaymentMethod.Code,
                    payment.PaymentMethod.Name,
                    payment.Amount,
                    payment.Status,
                    payment.ProcessedByStaffId,
                    payment.ProcessedByStaff.FullName,
                    payment.CreatedAt,
                    payment.ProcessedAt,
                    payment.ProcessedAt ?? payment.CreatedAt,
                    payment.ExpiresAt,
                    payment.TransactionRef,
                    payment.ParentPaymentDetailId,
                    payment.Ticket.TotalAmount,
                    payment.Ticket.PaidAmount,
                    payment.Ticket.RefundAmount,
                    payment.Ticket.ChangeAmount))
                .ToListAsync(ct);

            List<Row> allRows = all.Select(payment => ToRow(payment, now)).ToList();
            List<Row> rows = allRows
                .OrderByDescending(payment => payment.EventAt)
                .ThenByDescending(payment => payment.PaymentDetailId)
                .Take(query.Limit)
                .ToList();

            List<Row> ticketRows = allRows
                .GroupBy(row => row.TicketId)
                .Select(group => group.First())
                .ToList();

            var summary = new Summary(
                "processedAt|createdAt",
                allRows.Count,
                allRows.Count(row => row.Status == TicketPaymentStatus.Success),
                allRows.Count(row => row.Status == TicketPaymentStatus.Pending),
                allRows.Count(row => row.Status == TicketPaymentStatus.Cancelled),
                allRows.Count(row => row.Status == TicketPaymentStatus.Deleted),
                allRows.Where(row => row.Status == TicketPaymentStatus.Success).Sum(row => row.Amount),
                allRows.Where(row => row.Status == TicketPaymentStatus.Pending).Sum(row => row.Amount),
                allRows.Where(row => row.Status == TicketPaymentStatus.Cancelled).Sum(row => row.Amount),
                allRows.Where(row => row.Status == TicketPaymentStatus.Deleted).Sum(row => row.Amount),
                allRows.Sum(row => row.Amount),
                ticketRows.Sum(row => row.TicketTotalAmount),
                ticketRows.Sum(row => row.TicketPaidAmount),
                ticketRows.Sum(row => row.TicketOutstandingAmount),
                ticketRows.Sum(row => row.TicketRefundAmount),
                ticketRows.Sum(row => row.TicketChangeAmount));

            var breakdowns = new Breakdowns(
                BuildStatusBreakdowns(allRows),
                BuildMethodBreakdowns(allRows),
                BuildDailyBreakdowns(allRows));

            return Result.Success(new Response(summary, breakdowns, rows, rows.Count, allRows.Count, allRows.Count > rows.Count));
        }

        private static Result<ValidatedFilters> Validate(Query query)
        {
            if (query.Limit is < 1 or > 200)
            {
                return Failure<ValidatedFilters>("limit must be between 1 and 200");
            }

            if (query.Filter.CounterId is <= 0)
            {
                return Failure<ValidatedFilters>("counterId must be greater than 0");
            }

            if (query.Filter.AreaId is <= 0)
            {
                return Failure<ValidatedFilters>("areaId must be greater than 0");
            }

            if (query.TicketId is <= 0)
            {
                return Failure<ValidatedFilters>("ticketId must be greater than 0");
            }

            if (query.ProcessingStaffAccountId is <= 0)
            {
                return Failure<ValidatedFilters>("processingStaffAccountId must be greater than 0");
            }

            if (query.PaymentMethodId is <= 0)
            {
                return Failure<ValidatedFilters>("paymentMethodId must be greater than 0");
            }

            Result<string?> status = NormalizeStatus(query.Status);
            if (status.IsFailure)
            {
                return Result.Failure<ValidatedFilters>(status.Error);
            }

            Result<string?> pendingExpiration = NormalizePendingExpiration(query.PendingExpiration);
            if (pendingExpiration.IsFailure)
            {
                return Result.Failure<ValidatedFilters>(pendingExpiration.Error);
            }

            return Result.Success(new ValidatedFilters(status.Value, pendingExpiration.Value));
        }

        private static Result<string?> NormalizeStatus(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Result.Success<string?>(null);
            }

            string status = value.Trim().ToUpperInvariant();
            return status is TicketPaymentStatus.Pending or TicketPaymentStatus.Success or TicketPaymentStatus.Cancelled or TicketPaymentStatus.Deleted
                ? Result.Success<string?>(status)
                : Failure<string?>("status must be PENDING, SUCCESS, CANCELLED, or DELETED");
        }

        private static Result<string?> NormalizePendingExpiration(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return Result.Success<string?>(null);
            }

            string pendingExpiration = value.Trim().ToUpperInvariant();
            return pendingExpiration is PendingExpiration.Expired or PendingExpiration.Active
                ? Result.Success<string?>(pendingExpiration)
                : Failure<string?>("pendingExpiration must be EXPIRED or ACTIVE");
        }

        private static Result<T> Failure<T>(string description) =>
            Result.Failure<T>(new Error(InvalidArgumentsCode, description, ErrorType.Validation));

        private static Result<Response> InvalidArguments(string description) => Failure<Response>(description);

        private static Row ToRow(Projection payment, DateTime now) => new(
            payment.PaymentDetailId,
            payment.TicketId,
            payment.TicketCode,
            payment.TicketStatus,
            payment.TableId,
            payment.TableCode,
            payment.AreaId,
            payment.AreaName,
            payment.CounterId,
            payment.CounterName,
            payment.PaymentMethodId,
            payment.PaymentMethodCode,
            payment.PaymentMethodName,
            payment.Amount,
            payment.Status,
            payment.ProcessingStaffAccountId,
            payment.ProcessingStaffName,
            payment.CreatedAt,
            payment.ProcessedAt,
            payment.EventAt,
            payment.ExpiresAt,
            payment.Status == TicketPaymentStatus.Pending && payment.ExpiresAt is not null && payment.ExpiresAt < now,
            payment.TransactionReference,
            payment.ParentPaymentDetailId,
            payment.TicketTotalAmount,
            payment.TicketPaidAmount,
            Math.Max(0m, payment.TicketTotalAmount - payment.TicketPaidAmount),
            payment.TicketRefundAmount,
            payment.TicketChangeAmount);

        private static IReadOnlyList<StatusBreakdown> BuildStatusBreakdowns(IReadOnlyList<Row> rows) =>
            rows.GroupBy(row => row.Status)
                .Select(group => new StatusBreakdown(group.Key, group.Count(), group.Sum(row => row.Amount)))
                .OrderBy(row => StatusOrder(row.Status))
                .ToList();

        private static IReadOnlyList<MethodBreakdown> BuildMethodBreakdowns(IReadOnlyList<Row> rows) =>
            rows.GroupBy(row => new { row.PaymentMethodId, row.PaymentMethodCode, row.PaymentMethodName })
                .Select(group => new MethodBreakdown(group.Key.PaymentMethodId, group.Key.PaymentMethodCode, group.Key.PaymentMethodName, group.Count(), group.Sum(row => row.Amount)))
                .OrderByDescending(row => row.Amount)
                .ThenBy(row => row.PaymentMethodId)
                .ThenBy(row => row.PaymentMethodCode, StringComparer.Ordinal)
                .ThenBy(row => row.PaymentMethodName, StringComparer.Ordinal)
                .ToList();

        private static IReadOnlyList<DailyBreakdown> BuildDailyBreakdowns(IReadOnlyList<Row> rows) =>
            // Ngày Việt Nam: EventAt là mốc UTC, .Date trên nó dồn ca đêm sang hôm trước.
            rows.GroupBy(row => VietnamTime.Local(row.EventAt).Date)
                .OrderBy(group => group.Key)
                .Select(group => new DailyBreakdown(group.Key, group.Count(), group.Sum(row => row.Amount)))
                .ToList();

        private static int StatusOrder(string status) => status switch
        {
            TicketPaymentStatus.Pending => 0,
            TicketPaymentStatus.Success => 1,
            TicketPaymentStatus.Cancelled => 2,
            TicketPaymentStatus.Deleted => 3,
            _ => int.MaxValue,
        };

        private sealed record ValidatedFilters(string? Status, string? PendingExpiration);

        private static class PendingExpiration
        {
            public const string Expired = "EXPIRED";
            public const string Active = "ACTIVE";
        }

        private sealed record Projection(
            long PaymentDetailId,
            long TicketId,
            string TicketCode,
            string TicketStatus,
            int TableId,
            string TableCode,
            int AreaId,
            string AreaName,
            int CounterId,
            string CounterName,
            int PaymentMethodId,
            string PaymentMethodCode,
            string PaymentMethodName,
            decimal Amount,
            string Status,
            int ProcessingStaffAccountId,
            string ProcessingStaffName,
            DateTime CreatedAt,
            DateTime? ProcessedAt,
            DateTime EventAt,
            DateTime? ExpiresAt,
            string? TransactionReference,
            long? ParentPaymentDetailId,
            decimal TicketTotalAmount,
            decimal TicketPaidAmount,
            decimal TicketRefundAmount,
            decimal TicketChangeAmount);
    }
}
