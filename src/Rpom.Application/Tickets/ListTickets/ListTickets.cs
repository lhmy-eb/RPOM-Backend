using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Tickets.ListTickets;

public static class ListTickets
{
    public sealed record Query(
        string? Status,
        DateTime? FromDate,
        DateTime? ToDate,
        int? CounterId,
        int? AreaId,
        int? ShiftId,
        string? Search,
        int PageNumber = 1,
        int PageSize = 50) : IQuery<Page<Response>>;

    public sealed record Response(
        long TicketId,
        string TicketCode,
        int TableId,
        string TableCode,
        int AreaId,
        string AreaName,
        int CounterId,
        string CounterName,
        string Status,
        short GuestCount,
        string? WaiterName,
        DateTime OpenedAt,
        DateTime? ClosedAt,
        decimal TotalAmount,
        decimal PaidAmount,
        decimal RemainingAmount,
        string PaymentMethods,
        int OrderItemCount,
        // --- money breakdown (cashier ticket grid) ---
        decimal Subtotal,
        decimal DiscountAmount,
        decimal DiscountPercent,
        decimal VatAmount,
        decimal VatPercent,
        decimal ServiceChargeAmount,
        decimal ServiceChargePercent,
        string? Notes,
        string? ClosedByName,
        // --- e-invoice columns (absent invoice ⇒ all null) ---
        int? EInvoiceNumber,
        string? EInvoiceSeries,
        string? EInvoiceStatus,
        string? EInvoiceTaxCode);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Page<Response>>
    {
        public async Task<Result<Page<Response>>> Handle(Query q, CancellationToken ct)
        {
            IQueryable<Domain.Sales.Ticket> query = db.Tickets
                .Include(t => t.Table)
                .Include(t => t.Area)
                .Include(t => t.Counter)
                .Include(t => t.WaiterStaff);

            if (!string.IsNullOrWhiteSpace(q.Status))
                query = query.Where(t => t.Status == q.Status);

            if (q.FromDate.HasValue)
                query = query.Where(t => t.OpenedAt >= q.FromDate.Value);
            if (q.ToDate.HasValue)
                query = query.Where(t => t.OpenedAt <= q.ToDate.Value);

            if (q.CounterId.HasValue)
                query = query.Where(t => t.CounterId == q.CounterId.Value);
            if (q.AreaId.HasValue)
                query = query.Where(t => t.AreaId == q.AreaId.Value);
            if (q.ShiftId.HasValue)
                query = query.Where(t => t.ShiftId == q.ShiftId.Value);

            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                string s = q.Search.Trim().ToLower();
                query = query.Where(t =>
                    t.Code.ToLower().Contains(s) ||
#pragma warning disable CA1862
                    t.Table.Code.ToLower().Contains(s));
#pragma warning restore CA1862
            }

            int totalCount = await query.CountAsync(ct);

            var tickets = await query
                .OrderByDescending(t => t.OpenedAt)
                .Skip((q.PageNumber - 1) * q.PageSize)
                .Take(q.PageSize)
                .Select(t => new
                {
                    t.Id, t.Code, t.TableId, TableCode = t.Table.Code,
                    t.AreaId, AreaName = t.Area.Name,
                    t.CounterId, CounterName = t.Counter.Name,
                    t.Status, t.GuestCount,
                    WaiterName = t.WaiterStaff != null ? t.WaiterStaff.FullName : null,
                    t.OpenedAt, t.ClosedAt, t.TotalAmount, t.PaidAmount,
                    t.Subtotal, t.DiscountAmount, t.DiscountPercent,
                    t.VatAmount, t.VatPercent,
                    t.ServiceChargeAmount, t.ServiceChargePercent,
                    t.Notes
                })
                .ToListAsync(ct);

            // Load payment methods separately
            var ticketIds = tickets.Select(t => t.Id).ToList();
            var payByTicket = ticketIds.Count > 0
                ? (await db.TicketPaymentDetails
                    .Where(p => ticketIds.Contains(p.TicketId) && p.Status == Domain.Sales.TicketPaymentStatus.Success)
                    .Select(p => new { p.TicketId, p.PaymentMethod.Code })
                    .Distinct()
                    .ToListAsync(ct))
                .GroupBy(p => p.TicketId)
                .ToDictionary(g => g.Key, g => g.Select(p => p.Code).Distinct().OrderBy(c => c).ToList())
                : new Dictionary<long, List<string>>();

            // Load close-time snapshot (ClosedByName) separately — 1:1, may be absent while ticket is OPEN.
            // Note: .Contains on an empty ticketIds list translates to a no-op filter (no rows), so no
            // separate empty-list branch is needed here (unlike payByTicket's GroupBy/ToDictionary above).
            var closedByNameByTicket = await db.TicketInvoices
                .Where(ti => ticketIds.Contains(ti.TicketId))
                .Select(ti => new { ti.TicketId, ti.ClosedByName })
                .ToDictionaryAsync(ti => ti.TicketId, ti => ti.ClosedByName, ct);

            // Load e-invoice columns separately — 1:1, may be absent (no invoice requested)
            var eInvoiceByTicket = await db.EInvoices
                .Where(e => ticketIds.Contains(e.TicketId))
                .Select(e => new { e.TicketId, e.InvoiceNumber, e.InvoiceSeries, e.Status, e.TaxCode })
                .ToDictionaryAsync(e => e.TicketId, ct);

            var items = new List<Response>(tickets.Count);
            foreach (var t in tickets)
            {
                eInvoiceByTicket.TryGetValue(t.Id, out var einv);

                items.Add(new Response(
                    t.Id, t.Code, t.TableId, t.TableCode, t.AreaId, t.AreaName,
                    t.CounterId, t.CounterName, t.Status, t.GuestCount, t.WaiterName,
                    t.OpenedAt, t.ClosedAt, t.TotalAmount, t.PaidAmount,
                    Math.Max(0m, t.TotalAmount - t.PaidAmount),   // overpay belongs to RefundAmount
                    string.Join(" + ", payByTicket.GetValueOrDefault(t.Id, [])),
                    0, // OrderItemCount = 0 simplified for performance
                    t.Subtotal, t.DiscountAmount, t.DiscountPercent,
                    t.VatAmount, t.VatPercent,
                    t.ServiceChargeAmount, t.ServiceChargePercent,
                    t.Notes,
                    closedByNameByTicket.GetValueOrDefault(t.Id),
                    einv?.InvoiceNumber,
                    einv?.InvoiceSeries,
                    einv?.Status,
                    einv?.TaxCode));
            }

            return Result.Success(new Page<Response>(items, totalCount, q.PageNumber, q.PageSize));
        }
    }
}
