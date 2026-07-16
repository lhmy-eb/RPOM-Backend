using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.EInvoicing;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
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
        IDateTimeProvider clock,
        ICurrentStaff currentStaff) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            EInvoice? einv = await db.EInvoices.FirstOrDefaultAsync(e => e.TicketId == request.TicketId, ct);
            if (einv is null) return Result.Failure<Response>(EInvoiceErrors.NotFound);

            string wasStatus = einv.Status;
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

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            string summary = wasStatus == EInvoiceStatus.Published
                ? $"E-invoice cancelled via MInvoice (was PUBLISHED, No. {einv.InvoiceNumber}, MCQT {einv.Mcqt})"
                : $"E-invoice cancelled locally (was {wasStatus})";

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(EInvoice),
                EntityId = einv.TicketId,
                Action = "CANCEL",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = clock.UtcNow,
                Summary = summary,
            });

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(einv.TicketId, einv.Status));
        }
    }
}
