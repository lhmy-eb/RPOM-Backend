using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.User;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Conversations.ListConversations;

public static class ListConversations
{
    public sealed record Query : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(long Id, string? Title, int MessageCount, DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db, ICurrentStaff currentStaff)
        : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            int me = currentStaff.StaffAccountId;
            var rows = await db.AiConversations
                .Where(c => c.OwnerStaffId == me)
                .OrderByDescending(c => c.UpdatedAt)
                .Select(c => new Response(c.Id, c.Title, c.MessageCount, c.UpdatedAt))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
