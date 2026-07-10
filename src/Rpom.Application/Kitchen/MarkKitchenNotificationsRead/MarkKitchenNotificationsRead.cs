using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;
using Rpom.Domain.Operations;

namespace Rpom.Application.Kitchen.MarkKitchenNotificationsRead;
public static class MarkKitchenNotificationsRead
{
    public sealed record Command(long? UpToId) : ICommand<Response>;

    public sealed record Response(long LastReadId);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff, IDateTimeProvider clock)
        : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> Handle(Command request, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;

            long target = request.UpToId ?? await db.KitchenNotifications
                .OrderByDescending(n => n.Id)
                .Select(n => (long?)n.Id)
                .FirstOrDefaultAsync(ct) ?? 0L;

            KitchenNotificationReadState? state = await db.KitchenNotificationReadStates
                .FirstOrDefaultAsync(r => r.StaffAccountId == staffId, ct);

            DateTime now = clock.UtcNow;
            if (state is null)
            {
                state = new KitchenNotificationReadState
                {
                    StaffAccountId = staffId,
                    LastReadNotificationId = target,
                    UpdatedAt = now,
                };
                db.KitchenNotificationReadStates.Add(state);
            }
            else if (target > state.LastReadNotificationId) // cursor chỉ tiến
            {
                state.LastReadNotificationId = target;
                state.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);
            return Result.Success(new Response(state.LastReadNotificationId));
        }
    }
}
