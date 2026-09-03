using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Configuration;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.PublishEInvoice;

public sealed class EInvoicePublishService(
    IDbContext db,
    IEInvoiceGateway gateway,
    IConfigValueService config,
    IDateTimeProvider clock) : IEInvoicePublishService
{
    /// <summary>A PUBLISHING row younger than this is assumed to be another in-flight call
    /// (worker tick / manual button) and is left alone. Older rows are crash-recovery retries.</summary>
    private static readonly TimeSpan StuckThreshold = TimeSpan.FromMinutes(2);

    public async Task<Result> PublishAsync(long ticketId, CancellationToken ct)
    {
        EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == ticketId, ct);
        if (einv is null) return Result.Failure(EInvoiceErrors.NotFound);
        if (einv.Status is EInvoiceStatus.Published or EInvoiceStatus.Cancelled)
            return Result.Success();
        if (einv.Status == EInvoiceStatus.Publishing && einv.UpdatedAt >= clock.UtcNow - StuckThreshold)
            return Result.Success(); // another call is already mid-flight; leave it alone

        TicketInvoice? snap = await db.TicketInvoices.FirstOrDefaultAsync(t => t.TicketId == ticketId, ct);
        if (snap is null) return Result.Failure(EInvoiceErrors.NotFound);
        var lines = await db.TicketInvoiceLines
            .Where(l => l.TicketInvoiceId == snap.Id)
            .OrderBy(l => l.DisplayOrder).ToListAsync(ct);

        string series = await config.GetStringAsync(ConfigCodes.EInvoiceSeries, "", ct);
        string payMethod = await config.GetStringAsync(ConfigCodes.EInvoicePaymentMethodName, "TM/CK", ct);

        // Validate and project the immutable snapshot before mutating the request row or calling VAN.
        // A broken document remains Pending/Failed so operators can diagnose it safely and retry only
        // after its source data is corrected.
        DateOnly issueDate = EInvoicePayloadBuilder.ResolveIssueDate(snap.ClosedAt, clock.UtcNow);
        Result<EInvoicePublishRequest> request =
            EInvoicePayloadBuilder.Build(einv, snap, lines, series, payMethod, issueDate);
        if (request.IsFailure) return Result.Failure(request.Error);

        einv.Status = EInvoiceStatus.Publishing;
        einv.InvoiceSeries = series;
        einv.UpdatedAt = clock.UtcNow; // refresh so the stuck-check above doesn't treat a fresh start as stuck
        await db.SaveChangesAsync(ct);

        EInvoicePublishResult res = await gateway.PublishAsync(request.Value, ct);

        einv.Status = res.MappedStatus;
        // Persist any VAN identifiers MInvoice returned even on failure — never wipe a previously-stored value.
        if (res.InvoiceGuid is not null) einv.InvoiceGuid = res.InvoiceGuid;
        if (res.Mcqt is not null) einv.Mcqt = res.Mcqt;
        if (res.LookupCode is not null) einv.LookupCode = res.LookupCode;
        if (res.InvoiceNumber is not null) einv.InvoiceNumber = res.InvoiceNumber;
        if (res.Ok)
        {
            einv.PublishedAt = clock.UtcNow;
            einv.LastError = null;
        }
        else
        {
            einv.RetryCount += 1;
            einv.LastError = $"[{res.ErrorCode}] {res.ErrorMessage}";
        }
        einv.UpdatedAt = clock.UtcNow;
        await db.SaveChangesAsync(ct);

        return res.Ok ? Result.Success() : Result.Failure(EInvoiceErrors.PublishFailed);
    }
}
