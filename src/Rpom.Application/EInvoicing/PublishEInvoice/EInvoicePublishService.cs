using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.PublishEInvoice;

internal sealed class EInvoicePublishService(
    IDbContext db,
    IEInvoiceGateway gateway,
    IConfigValueService config) : IEInvoicePublishService
{
    public async Task<Result> PublishAsync(long ticketId, CancellationToken ct)
    {
        EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == ticketId, ct);
        if (einv is null) return Result.Failure(EInvoiceErrors.NotFound);
        if (einv.Status is EInvoiceStatus.Published or EInvoiceStatus.Cancelled)
            return Result.Success();

        TicketInvoice? snap = await db.TicketInvoices.FirstOrDefaultAsync(t => t.TicketId == ticketId, ct);
        if (snap is null) return Result.Failure(EInvoiceErrors.NotFound);
        var lines = await db.TicketInvoiceLines
            .Where(l => l.TicketInvoiceId == snap.Id)
            .OrderBy(l => l.DisplayOrder).ToListAsync(ct);

        string series = await config.GetStringAsync(ConfigCodes.EInvoiceSeries, "", ct);
        string payMethod = await config.GetStringAsync(ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ct);

        einv.Status = EInvoiceStatus.Publishing;
        einv.InvoiceSeries = series;
        await db.SaveChangesAsync(ct);

        EInvoicePublishRequest req = EInvoicePayloadBuilder.Build(einv, snap, lines, series, payMethod);
        EInvoicePublishResult res = await gateway.PublishAsync(req, ct);

        einv.Status = res.MappedStatus;
        if (res.Ok)
        {
            einv.Mcqt = res.Mcqt;
            einv.LookupCode = res.LookupCode;
            einv.InvoiceGuid = res.InvoiceGuid;
            einv.InvoiceNumber = res.InvoiceNumber;
            einv.PublishedAt = DateTime.UtcNow;
            einv.LastError = null;
        }
        else
        {
            einv.RetryCount += 1;
            einv.LastError = $"[{res.ErrorCode}] {res.ErrorMessage}";
        }
        einv.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        return res.Ok ? Result.Success() : Result.Failure(EInvoiceErrors.PublishFailed);
    }
}
