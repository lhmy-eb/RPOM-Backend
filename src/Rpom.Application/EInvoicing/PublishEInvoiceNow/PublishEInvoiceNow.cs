using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.PublishEInvoiceNow;

public static class PublishEInvoiceNow
{
    public sealed record Command(long TicketId) : ICommand<Response>;

    public sealed record Response(long TicketId, string Status);

    internal sealed class Handler(IDbContext db, IEInvoicePublishService publisher) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == request.TicketId, ct);
            if (einv is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            if (einv.Status == EInvoiceStatus.Published)
                return Result.Failure<Response>(EInvoiceErrors.AlreadyPublished);

            Result r = await publisher.PublishAsync(request.TicketId, ct);
            if (r.IsFailure) return Result.Failure<Response>(r.Error);

            EInvoice after = await db.EInvoices.AsNoTracking().FirstAsync(e => e.TicketId == request.TicketId, ct);

            return Result.Success(new Response(after.TicketId, after.Status));
        }
    }
}
