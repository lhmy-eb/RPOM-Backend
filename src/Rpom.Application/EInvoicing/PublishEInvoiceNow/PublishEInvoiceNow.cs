using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.EInvoicing.PublishEInvoiceNow;

public static class PublishEInvoiceNow
{
    /// <summary>
    ///     ICommitOnFailure: khi MInvoice từ chối, EInvoicePublishService đã ghi RetryCount,
    ///     LastError và các định danh VAN trả về. Rollback sẽ xoá đúng những thứ đó → retry vô hạn
    ///     và mất số hoá đơn MInvoice đã cấp. Lệnh này không chiếm TableLock nên miễn rollback là an toàn.
    /// </summary>
    public sealed record Command(long TicketId) : ICommand<Response>, ICommitOnFailure;

    public sealed record Response(long TicketId, string Status);

    internal sealed class Handler(IDbContext db, IEInvoicePublishService publisher, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            // Issuing by hand is allowed regardless of einvoice.enabled — that flag only decides
            // whether closing a bill pre-creates the request. Create it here when it is missing.
            EInvoice? einv = await ManualEInvoiceRequest
                .GetOrCreateAsync(db, request.TicketId, clock.UtcNow, ct);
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
