using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.ListEInvoices;

public static class ListEInvoices
{
    public sealed record Query(
        DateTime? FromDate,
        DateTime? ToDate,
        string? Search,
        string? Status,
        int PageNumber = 1,
        int PageSize = 50) : IQuery<Page<Response>>;

    public sealed record Response(
        long TicketId,
        DateTime InvoiceDate,
        int? InvoiceNumber,
        string TicketCode,
        string? TaxCode,
        string? CompanyName,
        string? Address,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        string? Mcqt,
        string? InvoiceSeries,
        string CustomerName,
        string? LookupCode,
        string Status,
        string? Notes);

    private sealed record MoneySnapshot(decimal AmountWithoutVat, decimal VatAmount, decimal TotalAmount);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Page<Response>>
    {
        public async Task<Result<Page<Response>>> Handle(Query q, CancellationToken ct)
        {
            IQueryable<EInvoice> query = db.EInvoices;

            if (!string.IsNullOrWhiteSpace(q.Status))
                query = query.Where(e => e.Status == q.Status);

            if (q.FromDate.HasValue)
                query = query.Where(e => e.CreatedAt >= q.FromDate.Value);
            if (q.ToDate.HasValue)
                query = query.Where(e => e.CreatedAt <= q.ToDate.Value);

            if (!string.IsNullOrWhiteSpace(q.Search))
            {
                string s = q.Search.Trim().ToLower();
                int? searchNumber = int.TryParse(s, out int n) ? n : null;
                query = query.Where(e =>
                    e.Ticket.Code.ToLower().Contains(s)
                    || (e.TaxCode != null && e.TaxCode.ToLower().Contains(s))
                    || e.CustomerName.ToLower().Contains(s)
                    || (searchNumber != null && e.InvoiceNumber == searchNumber));
            }

            int totalCount = await query.CountAsync(ct);

            var rows = await query
                .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.TicketId)
                .Skip((q.PageNumber - 1) * q.PageSize)
                .Take(q.PageSize)
                .Select(e => new
                {
                    e.TicketId,
                    InvoiceDate = e.PublishedAt ?? e.CreatedAt,
                    e.InvoiceNumber,
                    TicketCode = e.Ticket.Code,
                    e.TaxCode,
                    e.CustomerName,
                    e.BuyerType,
                    e.Address,
                    e.Mcqt,
                    e.InvoiceSeries,
                    e.LookupCode,
                    e.Status,
                    e.Notes,
                })
                .ToListAsync(ct);

            // Money comes from the immutable close-time snapshot. AmountWithoutVat is derived
            // backwards (Total - Vat), not forward (Subtotal - Discount + SC): RoundingKeys rounds
            // Subtotal/DiscountAmount to 2dp but VatAmount/TotalAmount to 0dp, so the forward sum
            // can be off by ~1 VND. MInvoice validates AmountWithoutVat + VatAmount == TotalAmount
            // on SaveSign, so the base must be derived from the two authoritative rounded figures.
            var ticketIds = rows.Select(r => r.TicketId).ToList();
            var snapById = await db.TicketInvoices
                .Where(ti => ticketIds.Contains(ti.TicketId))
                .Select(ti => new { ti.TicketId, ti.VatAmount, ti.TotalAmount })
                .ToDictionaryAsync(
                    x => x.TicketId,
                    x => new MoneySnapshot(x.TotalAmount - x.VatAmount, x.VatAmount, x.TotalAmount),
                    ct);

            var items = rows
                .Select(r =>
                {
                    snapById.TryGetValue(r.TicketId, out var snap);
                    return new Response(
                        TicketId: r.TicketId,
                        InvoiceDate: r.InvoiceDate,
                        InvoiceNumber: r.InvoiceNumber,
                        TicketCode: r.TicketCode,
                        TaxCode: r.TaxCode,
                        // Company name only when the buyer IS a company.
                        CompanyName: r.BuyerType == EInvoiceBuyerType.Company ? r.CustomerName : null,
                        Address: r.Address,
                        AmountWithoutVat: snap?.AmountWithoutVat ?? 0m,
                        VatAmount: snap?.VatAmount ?? 0m,
                        TotalAmount: snap?.TotalAmount ?? 0m,
                        Mcqt: r.Mcqt,
                        InvoiceSeries: r.InvoiceSeries,
                        CustomerName: r.CustomerName,
                        LookupCode: r.LookupCode,
                        Status: r.Status,
                        Notes: r.Notes);
                })
                .ToList();

            return Result.Success(new Page<Response>(items, totalCount, q.PageNumber, q.PageSize));
        }
    }
}
