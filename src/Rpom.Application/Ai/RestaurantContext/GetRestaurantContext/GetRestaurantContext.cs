using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Ai.RestaurantContext.GetRestaurantContext;

/// <summary>
///     Newest active <see cref="Rpom.Domain.Ai.AiRestaurantContext"/> row — free-text operating
///     context the lock-suggestion LLM reads (restock rhythm, signature dishes, ...). An unset
///     context is normal (nobody has written one yet), so this NEVER fails — it returns empty
///     content instead.
/// </summary>
public static class GetRestaurantContext
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(string Content, DateTime? UpdatedAt, string? UpdatedByFullName);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        public async Task<Result<Response>> Handle(Query query, CancellationToken ct)
        {
            var context = await db.AiRestaurantContexts.AsNoTracking()
                .Where(c => c.IsActive)
                .OrderByDescending(c => c.UpdatedAt).ThenByDescending(c => c.Id)
                .Select(c => new
                {
                    c.Content,
                    c.UpdatedAt,
                    UpdatedByFullName = c.UpdatedByStaff != null ? c.UpdatedByStaff.FullName : null,
                })
                .FirstOrDefaultAsync(ct);

            return Result.Success(context is null
                ? new Response(string.Empty, null, null)
                : new Response(context.Content, context.UpdatedAt, context.UpdatedByFullName));
        }
    }
}
