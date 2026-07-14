using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.GetEInvoiceDetail;

public static class GetEInvoiceDetail
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(Header Header, IReadOnlyList<Line> Lines);

    public sealed record Header(
        long TicketId,
        string TicketCode,
        string TableCode,
        DateTime InvoiceDate,
        int? InvoiceNumber,
        string? InvoiceSeries,
        string CustomerName,
        string BuyerType,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd,
        string? Notes,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        string Status,
        string? Mcqt,
        string? LookupCode,
        DateTime? PublishedAt,
        string? LastError);

    public sealed record Line(
        string ItemCode,
        string ItemName,
        string UomName,
        decimal Quantity,
        decimal UnitPrice,
        decimal VatPercent,
        decimal AmountWithoutVat,
        decimal VatAmount,
        decimal TotalAmount,
        int DisplayOrder);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices
                .Include(x => x.Ticket)
                .FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            TicketInvoice? snap = await db.TicketInvoices
                .FirstOrDefaultAsync(t => t.TicketId == request.TicketId, ct);

            List<Line> lines = snap is null
                ? []
                : await db.TicketInvoiceLines
                    .Where(l => l.TicketInvoiceId == snap.Id)
                    .OrderBy(l => l.DisplayOrder)
                    .Select(l => new Line(
                        l.ItemCode,
                        l.ItemName,
                        l.UomName,
                        l.Quantity,
                        l.UnitPrice,
                        l.VatPercent,
                        // Derived backwards (Total - Vat), not forward (Subtotal - Discount + SC):
                        // RoundingKeys rounds LineSubtotal/LineDiscount/LineSc to 2dp but
                        // LineVatItem/LineTotal to 0dp, so the forward sum can be off by ~1 VND.
                        // MInvoice validates AmountWithoutVat + VatAmount == TotalAmount on SaveSign,
                        // so the base must come from the two authoritative rounded figures.
                        l.TotalAmount - l.VatAmount,
                        l.VatAmount,
                        l.TotalAmount,
                        l.DisplayOrder))
                    .ToListAsync(ct);

            var header = new Header(
                TicketId: e.TicketId,
                TicketCode: e.Ticket.Code,
                TableCode: snap?.TableCode ?? string.Empty,
                InvoiceDate: e.PublishedAt ?? e.CreatedAt,
                InvoiceNumber: e.InvoiceNumber,
                InvoiceSeries: e.InvoiceSeries,
                CustomerName: e.CustomerName,
                BuyerType: e.BuyerType,
                TaxCode: e.TaxCode,
                Address: e.Address,
                Email: e.Email,
                PhoneNumber: e.PhoneNumber,
                Cccd: e.Cccd,
                Notes: e.Notes,
                // Same backwards derivation as the line level — see comment above.
                AmountWithoutVat: snap is null
                    ? 0m
                    : snap.TotalAmount - snap.VatAmount,
                VatAmount: snap?.VatAmount ?? 0m,
                TotalAmount: snap?.TotalAmount ?? 0m,
                Status: e.Status,
                Mcqt: e.Mcqt,
                LookupCode: e.LookupCode,
                PublishedAt: e.PublishedAt,
                LastError: e.LastError);

            return Result.Success(new Response(header, lines));
        }
    }
}
