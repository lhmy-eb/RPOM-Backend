using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Access;
using Rpom.Domain.Audit;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.UpdateTicketGuestCount;

/// <summary>
///     Sửa số khách của một phiếu đang mở. Trước đây số khách chỉ đặt được một lần lúc mở phiếu,
///     rồi chỉ đổi gián tiếp qua tách/gộp — nên phiếu lỡ mở sai số khách không có đường sửa, và
///     phiếu ghi 1 khách thì vĩnh viễn không tách được (luật tách đòi
///     <c>1 ≤ MovedGuestCount &lt; GuestCount</c>).
/// </summary>
public static class UpdateTicketGuestCount
{
    public sealed record Command(long TicketId, short GuestCount) : ICommand<Response>;

    public sealed record Response(long TicketId, short GuestCount);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.GuestCount).GreaterThan((short)0);
        }
    }

    internal sealed class Handler(
        IDbContext db,
        IDateTimeProvider clock,
        ICurrentStaff currentStaff,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            Ticket? ticket = await db.Tickets.FirstOrDefaultAsync(t => t.Id == request.TicketId, ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);

            if (ticket.Status != TicketStatus.Open)
                return Result.Failure<Response>(TicketErrors.NotOpen);

            short previous = ticket.GuestCount;
            if (previous == request.GuestCount)
                return Result.Success(new Response(ticket.Id, previous));

            DateTime now = clock.UtcNow;
            ticket.GuestCount = request.GuestCount;
            ticket.UpdatedAt = now;

            int staffId = currentStaff.StaffAccountId;
            StaffAccount staff = await db.StaffAccounts.FirstAsync(s => s.Id == staffId, ct);

            db.AuditLogs.Add(new AuditLog
            {
                EntityType = nameof(Ticket),
                EntityId = ticket.Id,
                Action = "UPDATE",
                ActorStaffAccountId = staffId,
                ActorFullName = staff.FullName,
                Timestamp = now,
                Summary = $"Guest count changed {previous} → {request.GuestCount} on ticket {ticket.Code}",
            });

            await db.SaveChangesAsync(ct);

            // Số khách hiện trên card sơ đồ bàn và trong picker chọn phiếu.
            await versionService.BumpAsync(
                VersionScopes.FloorPlan, $"Ticket.UpdateGuestCount(id={ticket.Id})", ct);

            return Result.Success(new Response(ticket.Id, ticket.GuestCount));
        }
    }
}
