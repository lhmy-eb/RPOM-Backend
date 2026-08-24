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

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(200);
            RuleFor(x => x.TaxCode).MaximumLength(20).TaxCodeFormat();
            RuleFor(x => x.Address).MaximumLength(500);
            RuleFor(x => x.Email).MaximumLength(200).EmailFormat();
            RuleFor(x => x.PhoneNumber).MaximumLength(20).PhoneFormat();
            RuleFor(x => x.Cccd).MaximumLength(20).CccdFormat();
        }
    }

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        ICurrentStaff currentStaff) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            // Creates the request on first save when the bill closed without one.
            EInvoice? einv = await ManualEInvoiceRequest
                .GetOrCreateAsync(db, request.TicketId, clock.UtcNow, ct);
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

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(EInvoice),
                EntityId = einv.TicketId,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = clock.UtcNow,
                Summary = $"E-invoice buyer updated: {einv.CustomerName}"
                          + (isCompany ? $" (MST {einv.TaxCode})" : ""),
            });

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(einv.TicketId, einv.BuyerType));
        }
    }
}
