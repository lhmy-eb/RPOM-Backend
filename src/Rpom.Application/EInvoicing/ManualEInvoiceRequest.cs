using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing;

/// <summary>
///     Issuing an e-invoice by hand for a bill that has no request row yet.
///
///     <para>
///     <see cref="Cashier.CloseTicket.CloseTicket"/> is the only place that creates an
///     <see cref="EInvoice"/>, and only when <c>einvoice.enabled</c> was on at the moment the bill
///     closed. Every other use case starts by looking the row up and fails with
///     <see cref="EInvoiceErrors.NotFound"/> when it is missing — so a bill closed while the flag
///     was off could never be invoiced, not even after switching the flag back on, because nothing
///     re-runs for past tickets. The bill content is never the problem: <see cref="TicketInvoice"/>
///     is written unconditionally on close and holds every line the payload needs.
///     </para>
///
///     <para>
///     The row created here carries <c>ScheduledPublishAt = null</c> on purpose. The worker selects
///     <c>Status == Pending &amp;&amp; ScheduledPublishAt &lt;= now</c>, and NULL never satisfies
///     that, so a hand-made request stays put until a cashier publishes it. Stamping a real time
///     instead would let the worker send an invoice to the tax authority off the back of someone
///     merely opening the dialog — and a published invoice can only be cancelled, not undone.
///     </para>
/// </summary>
internal static class ManualEInvoiceRequest
{
    /// <summary>
    ///     The request row for <paramref name="ticketId"/>, building and persisting one if the bill
    ///     is closed and has no request yet. Null when the ticket does not exist, is still open, or
    ///     has no <see cref="TicketInvoice"/> snapshot — there is nothing to invoice in those cases.
    /// </summary>
    public static async Task<EInvoice?> GetOrCreateAsync(
        IDbContext db, long ticketId, DateTime now, CancellationToken ct)
    {
        EInvoice? existing = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == ticketId, ct);
        if (existing is not null) return existing;

        EInvoice? draft = await BuildDraftAsync(db, ticketId, now, ct);
        if (draft is null) return null;

        db.EInvoices.Add(draft);
        await db.SaveChangesAsync(ct);
        return draft;
    }

    /// <summary>
    ///     The row a manual issue WOULD create, without writing it. Lets a read-only caller render
    ///     the dialog for a bill that has no request yet; the row appears only once the cashier
    ///     saves buyer details or publishes.
    /// </summary>
    public static async Task<EInvoice?> BuildDraftAsync(
        IDbContext db, long ticketId, DateTime now, CancellationToken ct)
    {
        var ticket = await db.Tickets
            .Where(t => t.Id == ticketId)
            .Select(t => new
            {
                t.Id, t.Status,
                t.BuyerCustomerName, t.BuyerTaxCode, t.BuyerAddress,
                t.BuyerEmail, t.BuyerPhoneNumber, t.BuyerCccd,
            })
            .FirstOrDefaultAsync(ct);
        if (ticket is null || ticket.Status != TicketStatus.Closed) return null;

        bool hasSnapshot = await db.TicketInvoices.AnyAsync(t => t.TicketId == ticketId, ct);
        if (!hasSnapshot) return null;

        // Same buyer mapping CloseTicket uses, so a hand-made request is indistinguishable
        // from an auto-created one apart from ScheduledPublishAt.
        string? taxCode = ticket.BuyerTaxCode;
        bool isCompany = !string.IsNullOrWhiteSpace(taxCode);

        return new EInvoice
        {
            TicketId = ticket.Id,
            CustomerName = ticket.BuyerCustomerName ?? "Khách lẻ",
            TaxCode = isCompany ? taxCode : null,
            Address = ticket.BuyerAddress,
            Email = ticket.BuyerEmail,
            PhoneNumber = ticket.BuyerPhoneNumber,
            Cccd = ticket.BuyerCccd,
            BuyerType = isCompany ? EInvoiceBuyerType.Company : EInvoiceBuyerType.Individual,
            Status = EInvoiceStatus.Pending,
            ScheduledPublishAt = null,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }
}
