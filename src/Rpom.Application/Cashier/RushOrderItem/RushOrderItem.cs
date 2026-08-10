using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.RushOrderItem;

/// <summary>
///     Cashier/Order Staff flags (or clears) one or more order-item lines as RUSH → KDS shows a fire/priority
///     marker on the line and, because the order can be collapsed, on the containing order too. Set menu
///     components inherit their parent line's flag (KDS reads the parent OrderItem). Does NOT reorder KDS —
///     display marker only. Only affects still-active lines (PENDING/PROCESSING/READY). Turning rush ON is
///     allowed ONLY on a line that is still cookable (PENDING/PROCESSING — READY is already cooked) AND
///     currently late (own IsLate, or — for a set menu — any late component); turning rush OFF is always
///     allowed on any active line, so a flag set while PROCESSING can still be cleared once READY.
///     Bumps KITCHEN + FLOOR_PLAN.
/// </summary>
public static class RushOrderItem
{
    public sealed record Command(long TicketId, IReadOnlyList<long> OrderItemIds, bool Rush) : ICommand<Response>;
    public sealed record Response(int UpdatedCount, bool Rush);

    internal sealed class Validator : AbstractValidator<Command>
    {
        public Validator()
        {
            RuleFor(x => x.TicketId).GreaterThan(0);
            RuleFor(x => x.OrderItemIds).NotEmpty();
        }
    }

    /// <summary>Dòng còn nằm trên KDS. DONE/CANCELLED thì cờ rush không còn ý nghĩa gì.</summary>
    private static readonly string[] ActiveStatuses =
        [OrderItemStatus.Pending, OrderItemStatus.Processing, OrderItemStatus.Ready];

    /// <summary>
    ///     Chỉ hối được món bếp còn có thể làm nhanh hơn. READY là đã nấu xong — hối vô nghĩa.
    ///     Cố tình KHÔNG dùng cho nhánh tắt rush: món được hối lúc PROCESSING rồi chuyển sang
    ///     READY vẫn phải gỡ được cờ, nếu không icon lửa kẹt trên KDS tới lúc món rời bảng.
    /// </summary>
    private static readonly string[] RushableStatuses =
        [OrderItemStatus.Pending, OrderItemStatus.Processing];

    internal sealed class Handler(
        IDbContext db,
        ICurrentStaff currentStaff,
        IDateTimeProvider clock,
        ITableOperationGuard guard,
        IVersionService versionService) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            var ticket = await db.Tickets
                .Where(t => t.Id == request.TicketId)
                .Select(t => new { t.Id, t.TableId, t.Status })
                .FirstOrDefaultAsync(ct);
            if (ticket is null) return Result.Failure<Response>(TicketErrors.NotFound);
            if (ticket.Status != TicketStatus.Open) return Result.Failure<Response>(TicketErrors.NotOpen);

            Result held = await guard.EnsureHeldAsync(ticket.TableId, currentStaff.StaffAccountId, ct);
            if (held.IsFailure) return Result.Failure<Response>(held.Error);

            var ids = request.OrderItemIds.Distinct().ToList();
            var items = await db.OrderItems
                .Where(oi => ids.Contains(oi.Id) && oi.TicketId == request.TicketId)
                .ToListAsync(ct);

            if (items.Count != ids.Count) return Result.Failure<Response>(OrderItemErrors.WrongTicket);

            // Rush chỉ có nghĩa với dòng đang còn chạy; dòng đã DONE/CANCELLED không đẩy được xuống bếp.
            if (items.Any(oi => !ActiveStatuses.Contains(oi.Status)))
                return Result.Failure<Response>(OrderItemErrors.NotActive);

            // Đúng quy trình: chỉ được HỐI món đang trễ (chưa trễ mà hối là sai). Chỉ gate khi bật rush;
            // tắt rush luôn cho phép. Set menu: container không kitchen-routed nên không tự mang cờ trễ →
            // tính "trễ" của dòng qua bất kỳ component nào của nó đang trễ.
            if (request.Rush)
            {
                if (items.Any(oi => !RushableStatuses.Contains(oi.Status)))
                    return Result.Failure<Response>(OrderItemErrors.NotRushable);

                HashSet<long> lateParentIds = (await db.OrderItemDetails
                    .Where(d => ids.Contains(d.OrderItemId) && d.IsLate)
                    .Select(d => d.OrderItemId)
                    .Distinct()
                    .ToListAsync(ct)).ToHashSet();

                if (items.Any(oi => !oi.IsLate && !lateParentIds.Contains(oi.Id)))
                    return Result.Failure<Response>(OrderItemErrors.NotLate);
            }

            DateTime now = clock.UtcNow;
            int updated = 0;
            foreach (var oi in items.Where(oi => oi.IsRushed != request.Rush))
            {
                oi.IsRushed = request.Rush;
                oi.UpdatedAt = now;
                updated++;
            }

            if (updated == 0) return Result.Success(new Response(0, request.Rush)); // no-op

            await db.SaveChangesAsync(ct);
            await versionService.BumpAsync(VersionScopes.Kitchen, $"Rush(ticketId={ticket.Id})", ct);
            await versionService.BumpAsync(VersionScopes.FloorPlan, $"Rush(ticketId={ticket.Id})", ct);

            return Result.Success(new Response(updated, request.Rush));
        }
    }
}
