using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Domain.Common;

namespace Rpom.Application.Access.ListAssignableRoles;

/// <summary>
///     Roles offered when assigning one to a staff account, with the elevated roles removed:
///     OWNER, MANAGER and ADMIN_VENDOR. Kept separate from ListRoles because that one drives the role tree
///     in the account window, which must keep showing every role (a Manager account still has to
///     appear somewhere).
///     Custom roles created by the Owner are included — only the two elevated system roles are held
///     back, so a new role does not need a code change here to become assignable.
/// </summary>
public static class ListAssignableRoles
{
    public sealed record Query : IQuery<Response>;

    public sealed record Response(IReadOnlyList<RoleItem> Roles);

    public sealed record RoleItem(int Id, string Code, string Name, string? Description);

    internal sealed class Handler(IDbContext db) : IQueryHandler<Query, Response>
    {
        private static readonly string[] Excluded = [Roles.Manager, Roles.AdminVendor, Roles.Owner];

        public async Task<Result<Response>> Handle(Query request, CancellationToken ct)
        {
            List<RoleItem> rows = await db.Roles
                .Where(r => r.IsActive && !Excluded.Contains(r.Code))
                .OrderBy(r => r.Name)
                .Select(r => new RoleItem(r.Id, r.Code, r.Name, r.Description))
                .ToListAsync(ct);

            return Result.Success(new Response(rows));
        }
    }
}
