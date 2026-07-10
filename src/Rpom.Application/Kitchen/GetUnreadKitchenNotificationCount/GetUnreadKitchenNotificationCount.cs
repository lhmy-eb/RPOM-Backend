using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Kitchen.GetUnreadKitchenNotificationCount;
public static class GetUnreadKitchenNotificationCount
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(int UnreadCount, long? LatestId, long LastReadId);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            int staffId = currentStaff.StaffAccountId;

            long lastReadId = await db.KitchenNotificationReadStates
                .Where(r => r.StaffAccountId == staffId)
                .Select(r => r.LastReadNotificationId)
                .FirstOrDefaultAsync(ct); // 0 nếu chưa có cursor

            long? latestId = await db.KitchenNotifications
                .OrderByDescending(n => n.Id)
                .Select(n => (long?)n.Id)
                .FirstOrDefaultAsync(ct);

            int unread = await db.KitchenNotifications
                .CountAsync(n => n.Id > lastReadId, ct);

            return Result.Success(new Response(unread, latestId, lastReadId));
        }
    }
}
