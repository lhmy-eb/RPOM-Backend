using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.UpdateEInvoiceBuyer;

public static class UpdateEInvoiceBuyer
{
    public sealed record Command(
        long TicketId,
        string CustomerName,
        string? TaxCode,
        string? Address,
        string? Email,
        string? PhoneNumber,
        string? Cccd) : ICommand<Response>;

    public sealed record Response(long TicketId, string BuyerType);

    internal sealed class Handler(IDbContext db, IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == request.TicketId, ct);
            if (einv is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            if (einv.Status != EInvoiceStatus.Pending && einv.Status != EInvoiceStatus.Failed)
                return Result.Failure<Response>(EInvoiceErrors.BuyerNotEditable);

            bool isCompany = !string.IsNullOrWhiteSpace(request.TaxCode);

            einv.CustomerName = request.CustomerName;
            einv.TaxCode = isCompany ? request.TaxCode!.Trim() : null;
            einv.Address = request.Address;
            einv.Email = request.Email;
            einv.PhoneNumber = request.PhoneNumber;
            einv.Cccd = request.Cccd;
            einv.BuyerType = isCompany ? EInvoiceBuyerType.Company : EInvoiceBuyerType.Individual;
            einv.UpdatedAt = clock.UtcNow;

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(einv.TicketId, einv.BuyerType));
        }
    }
}
