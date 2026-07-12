using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.CancelEInvoice;

public static class CancelEInvoice
{
    public sealed record Command(long TicketId) : ICommand<Response>;

    public sealed record Response(long TicketId, string Status);

    internal sealed class Handler(
        IDbContext db,
        IEInvoiceGateway gateway,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == request.TicketId, ct);
            if (einv is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            if (einv.Status == EInvoiceStatus.Published)
            {
                if (string.IsNullOrWhiteSpace(einv.InvoiceGuid))
                    return Result.Failure<Response>(EInvoiceErrors.CancelNotAllowed);

                Result cancelResult = await gateway.CancelAsync(einv.InvoiceGuid, ct);
                if (cancelResult.IsFailure) return Result.Failure<Response>(cancelResult.Error);
            }
            else if (einv.Status != EInvoiceStatus.Pending && einv.Status != EInvoiceStatus.Failed)
            {
                return Result.Failure<Response>(EInvoiceErrors.CancelNotAllowed);
            }

            einv.Status = EInvoiceStatus.Cancelled;
            einv.UpdatedAt = clock.UtcNow;

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(einv.TicketId, einv.Status));
        }
    }
}
