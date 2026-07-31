using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Access;
using Rpom.Domain.Common;

namespace Rpom.Application.Lookups.GetManagers;

/// <summary>
///     Manager-level accounts a cashier can name as the person responsible for a sensitive action
///     (e.g. cancelling a whole ticket). Accountability record only — this is NOT an authorization
///     check, so the payload stays minimal (no username / contact details).
/// </summary>
public static class GetManagers
{
    public sealed record Query : IQuery<IReadOnlyList<ManagerItem>>;

    public sealed record ManagerItem(int Id, string FullName, string RoleCode);

    internal sealed class Handler(IDbContext dbContext)
        : IQueryHandler<Query, IReadOnlyList<ManagerItem>>
    {
        public async Task<Result<IReadOnlyList<ManagerItem>>> Handle(Query request, CancellationToken ct)
        {
            List<ManagerItem> rows = await dbContext.StaffAccounts
                .Where(s => s.IsActive
                            && !s.IsLocked
                            && (s.Role.Code == Roles.Owner || s.Role.Code == Roles.Manager))
                .OrderBy(s => s.FullName)
                .Select(s => new ManagerItem(s.Id, s.FullName, s.Role.Code))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<ManagerItem>>(rows);
        }
    }
}
