using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.Monitor.ListAiConversations;

/// <summary>
///     Admin view over ALL conversations of ALL users (no OwnerStaffId filter) — for the
///     "AI monitor" ERP screen (Permissions.AiMonitor, Owner/Manager only).
/// </summary>
public static class ListAiConversations
{
    public sealed record Query(int? Take = 100) : IQuery<IReadOnlyList<Response>>;

    public sealed record Response(long Id, string? Title, string? OwnerName, string Status, int MessageCount, DateTime UpdatedAt);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, IReadOnlyList<Response>>
    {
        public async Task<Result<IReadOnlyList<Response>>> Handle(Query q, CancellationToken ct)
        {
            var rows = await db.AiConversations
                .Include(c => c.OwnerStaff)
                .OrderByDescending(c => c.UpdatedAt)
                .Take(q.Take ?? 100)
                .Select(c => new Response(
                    c.Id,
                    c.Title,
                    c.OwnerStaff != null ? c.OwnerStaff.FullName : null,
                    c.Status,
                    c.MessageCount,
                    c.UpdatedAt))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<Response>>(rows);
        }
    }
}
