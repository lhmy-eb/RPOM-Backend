using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;
using Rpom.Domain.Sales.CashDrawer;

namespace Rpom.Application.CashDocuments.VoidCashDocument;

/// <summary>
///     Void (soft-cancel) a cash voucher (Receive/Payment). Allowed only while the voucher is
///     ACTIVE and its cash drawer session is still OPEN — once the drawer closes, its totals are
///     locked. Detail rows (Receive/Payment) are kept for audit; only Document.Status flips.
/// </summary>
public static class VoidCashDocument
{
    public sealed record Command(long DocumentId, string? Reason) : ICommand<Response>;

    public sealed record Response(long DocumentId, string Status);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.DocumentId).GreaterThan(0);
            RuleFor(x => x.Reason).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Document? doc = await db.Documents.FirstOrDefaultAsync(x => x.Id == request.DocumentId, ct);
            if (doc is null)
            {
                return Result.Failure<Response>(CashDocumentErrors.NotFound);
            }
            if (doc.Status == DocumentStatus.Voided)
            {
                return Result.Failure<Response>(CashDocumentErrors.AlreadyVoided);
            }

            long? sessionId = doc.Direction == DocumentDirection.Receive
                ? await db.Receives.Where(r => r.DocumentId == doc.Id).Select(r => (long?)r.CashDrawerSessionId).FirstOrDefaultAsync(ct)
                : await db.Payments.Where(p => p.DocumentId == doc.Id).Select(p => (long?)p.CashDrawerSessionId).FirstOrDefaultAsync(ct);
            if (sessionId is null)
            {
                return Result.Failure<Response>(CashDocumentErrors.NotFound);
            }

            string sessionStatus = await db.CashDrawerSessions
                .Where(s => s.Id == sessionId.Value).Select(s => s.Status).FirstAsync(ct);
            if (sessionStatus != CashDrawerStatus.Open)
            {
                return Result.Failure<Response>(CashDocumentErrors.SessionClosed);
            }

            DateTime now = clock.UtcNow;
            int staffId = currentStaff.StaffAccountId;
            doc.Status = DocumentStatus.Voided;
            doc.UpdatedAt = now;

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Document),
                EntityId = doc.Id,
                Action = "VOID",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Huỷ phiếu {doc.Code}"
                          + (string.IsNullOrWhiteSpace(request.Reason) ? "" : $" — {request.Reason.Trim()}")
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(doc.Id, doc.Status));
        }
    }
}
