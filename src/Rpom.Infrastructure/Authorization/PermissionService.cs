using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Authorization;
using Rpom.Application.Abstraction.Data;
using Rpom.Domain.Common;

namespace Rpom.Infrastructure.Authorization;

/// <summary>
///     Resolves a staff account's effective permission codes by joining
///     StaffAccountPermission → Permission. Called once per authenticated request
///     by CustomClaimsTransformation. Result is augmented into ClaimsPrincipal so
///     downstream endpoint checks read from claims (in-memory) rather than re-query.
///     <para>
///         Account state is re-checked here on every request, not just at login. Login validates
///         IsActive/IsLocked once and then issues a token good for hours, so without this an
///         account deactivated mid-shift keeps working until its token expires — "tắt kích hoạt"
///         would only block the next sign-in, never the session already running. Returning no
///         permissions fails every RequireAuthorization check, which drops the caller back to
///         the login screen on their next request.
///     </para>
/// </summary>
internal sealed class PermissionService(IDbContext dbContext) : IPermissionService
{
    public async Task<Result<PermissionsResponse>> GetUserPermissionsAsync(
        int staffAccountId,
        CancellationToken cancellationToken = default)
    {
        bool usable = await dbContext.StaffAccounts
            .AnyAsync(x => x.Id == staffAccountId && x.IsActive && !x.IsLocked, cancellationToken);

        if (!usable)
        {
            return Result.Success(new PermissionsResponse(staffAccountId, []));
        }

        List<string> codes = await dbContext.StaffAccountPermissions
            .Where(x => x.StaffAccountId == staffAccountId)
            .Select(x => x.Permission.Code)
            .ToListAsync(cancellationToken);

        return Result.Success(new PermissionsResponse(staffAccountId, codes.ToHashSet()));
    }
}
