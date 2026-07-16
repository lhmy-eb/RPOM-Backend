using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.GetEInvoicePdf;

public static class GetEInvoicePdf
{
    public sealed record Query(long TicketId) : IQuery<byte[]>;

    internal sealed class Handler(IDbContext db, IEInvoiceGateway gateway)
        : IQueryHandler<Query, byte[]>
    {
        public async Task<Result<byte[]>> Handle(Query request, CancellationToken ct)
        {
            EInvoice? e = await db.EInvoices
                .FirstOrDefaultAsync(x => x.TicketId == request.TicketId, ct);
            if (e is null) return Result.Failure<byte[]>(EInvoiceErrors.NotFound);

            // Only a published invoice has a document on the VAN side.
            if (e.Status != EInvoiceStatus.Published || string.IsNullOrEmpty(e.InvoiceGuid))
                return Result.Failure<byte[]>(EInvoiceErrors.NotPublished);

            // key_api is the ticket id — the same value publish sent.
            string keyApi = e.TicketId.ToString(CultureInfo.InvariantCulture);
            return await gateway.GetPdfAsync(e.InvoiceGuid, keyApi, ct);
        }
    }
}
