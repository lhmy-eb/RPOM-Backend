using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.GetTicketInvoiceLines;

public static class GetTicketInvoiceLines
{
    public sealed record Query(long TicketId) : IQuery<Response>;

    public sealed record Response(IReadOnlyList<Line> Lines);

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
            TicketInvoice? snap = await db.TicketInvoices
                .FirstOrDefaultAsync(t => t.TicketId == request.TicketId, ct);
            if (snap is null) return Result.Failure<Response>(TicketInvoiceErrors.NotFound);

            List<Line> lines = await db.TicketInvoiceLines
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
                    // Same invariant as GetEInvoiceDetail — base must come from the two
                    // authoritative rounded figures so AmountWithoutVat + VatAmount == TotalAmount.
                    l.TotalAmount - l.VatAmount,
                    l.VatAmount,
                    l.TotalAmount,
                    l.DisplayOrder))
                .ToListAsync(ct);

            return Result.Success(new Response(lines));
        }
    }
}
