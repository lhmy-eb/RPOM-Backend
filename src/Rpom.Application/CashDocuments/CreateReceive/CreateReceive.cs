using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Documents;

namespace Rpom.Application.CashDocuments.CreateReceive;

/// <summary>
///     Create a receive voucher (phiếu thu) — cash paid INTO the drawer that is not sale
///     revenue (e.g. góp quỹ lẻ, hoàn tiền nhà cung cấp). Requires an OPEN CashDrawerSession
///     at the counter and a RECEIVE-direction DocumentType.
/// </summary>
public static class CreateReceive
{
    public sealed record Command(
        int CounterId,
        int DocumentTypeId,
        decimal Amount,
        string? PartyName,
        string? Description) : ICommand<Response>;

    public sealed record Response(
        long DocumentId,
        string Code,
        string Direction,
        int DocumentTypeId,
        string DocumentTypeName,
        decimal Amount,
        string? PartyName,
        string? Description,
        long CashDrawerSessionId,
        int CounterId,
        string Status,
        DateTime CreatedAt);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.CounterId).GreaterThan(0);
            RuleFor(x => x.DocumentTypeId).GreaterThan(0);
            RuleFor(x => x.Amount).GreaterThan(0);
            RuleFor(x => x.PartyName).MaximumLength(200);
            RuleFor(x => x.Description).MaximumLength(500);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Result<CashDocumentFactory.Context> ctx = await CashDocumentFactory.ResolveAsync(
                db, request.CounterId, request.DocumentTypeId, DocumentDirection.Receive, ct);
            if (ctx.IsFailure)
            {
                return Result.Failure<Response>(ctx.Error);
            }

            DateTime now = clock.UtcNow;
            // Ngày chứng từ là ngày Việt Nam — cùng loại lỗi đã sửa ở ngày hóa đơn điện tử:
            // phiếu lập lúc 1h sáng sẽ mang ngày hôm trước nếu bóc ngày thẳng từ mốc UTC.
            DateOnly date = VietnamTime.DateOf(now);
            int staffId = currentStaff.StaffAccountId;
            string code = await CashDocumentFactory.NextCodeAsync(db, DocumentDirection.Receive, date, ct);

            var document = new Document
            {
                Code = code,
                DocumentTypeId = ctx.Value.Type.Id,
                Direction = DocumentDirection.Receive,
                DocumentDate = date,
                Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
                Status = DocumentStatus.Active,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Documents.Add(document);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                // Race condition safety net — two concurrent creates computed the same
                // (Direction, Date) code; the unique index on documents.code caught it.
                return Result.Failure<Response>(CashDocumentErrors.CodeConflict);
            }

            var receive = new Receive
            {
                DocumentId = document.Id,
                CashDrawerSessionId = ctx.Value.CashDrawerSessionId,
                CounterId = request.CounterId,
                Amount = request.Amount,
                PayerName = string.IsNullOrWhiteSpace(request.PartyName) ? null : request.PartyName.Trim(),
                CreatedAt = now
            };
            db.Receives.Add(receive);

            StaffAccount staff = await db.StaffAccounts.FirstAsync(x => x.Id == staffId, ct);
            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Document),
                EntityId = document.Id,
                Action = "RECEIVE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Phiếu thu {code}: {request.Amount:N0}đ ({ctx.Value.Type.Name})"
            });
            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(
                document.Id, code, DocumentDirection.Receive,
                ctx.Value.Type.Id, ctx.Value.Type.Name,
                receive.Amount, receive.PayerName, document.Description,
                receive.CashDrawerSessionId, receive.CounterId,
                document.Status, now));
        }
    }
}
