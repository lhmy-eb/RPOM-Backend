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

namespace Rpom.Application.Cashier.UpdateTicketBuyer;

public static class UpdateTicketBuyer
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
            Ticket? ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);

            if (ticket.Status != TicketStatus.Open)
                return Result.Failure<Response>(TicketErrors.NotOpen);

            bool isCompany = !string.IsNullOrWhiteSpace(request.TaxCode);

            ticket.BuyerCustomerName = request.CustomerName.Trim();
            ticket.BuyerTaxCode = isCompany ? request.TaxCode!.Trim() : null;
            ticket.BuyerAddress = request.Address?.Trim();
            ticket.BuyerEmail = request.Email?.Trim();
            ticket.BuyerPhoneNumber = request.PhoneNumber?.Trim();
            ticket.BuyerCccd = request.Cccd?.Trim();
            ticket.BuyerType = isCompany ? "COMPANY" : "INDIVIDUAL";
            ticket.UpdatedAt = clock.UtcNow;

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = clock.UtcNow,
                Summary = $"Ticket buyer updated: {ticket.BuyerCustomerName}"
                          + (isCompany ? $" (MST {ticket.BuyerTaxCode})" : ""),
            });

            await db.SaveChangesAsync(ct);

            return Result.Success(new Response(ticket.Id, ticket.BuyerType));
        }
    }
}
