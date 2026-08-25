using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Data;

namespace Rpom.Application.Access;

/// <summary>
///     Shared "do not lock everyone out" check.
///     <para>
///         Permissions in RPOM are per-account grants in StaffAccountPermission — Role is only a
///         label (see <see cref="Roles" />), and PermissionService reads nothing but that table.
///         So the accounts still holding <see cref="Permissions.PermissionAssign" /> are the only
///         way back in: once the last usable one loses it — grant removed, account deactivated or
///         locked — no API call can restore any permission to anybody, and the database has to be
///         repaired by hand. Restarting does not help either, BootstrapStaffSeeder skips usernames
///         that already exist.
///     </para>
/// </summary>
internal static class AccessGuards
{
    /// <summary>
    ///     True when <paramref name="staffAccountId" /> holds permission:assign and is the last
    ///     active, unlocked account that does — i.e. taking its access away closes the last door.
    ///     False when the account never had the permission, so callers can run this check
    ///     unconditionally.
    /// </summary>
    public static async Task<bool> IsLastPermissionAdminAsync(
        IDbContext db,
        int staffAccountId,
        CancellationToken ct)
    {
        bool holdsPermission = await db.StaffAccountPermissions
            .AnyAsync(
                x => x.StaffAccountId == staffAccountId
                     && x.Permission.Code == Permissions.PermissionAssign,
                ct);

        if (!holdsPermission)
        {
            return false;
        }

        bool anotherOneExists = await db.StaffAccountPermissions
            .Where(x => x.StaffAccountId != staffAccountId
                        && x.Permission.Code == Permissions.PermissionAssign)
            .Join(
                db.StaffAccounts.Where(s => s.IsActive && !s.IsLocked),
                grant => grant.StaffAccountId,
                account => account.Id,
                (grant, account) => account.Id)
            .AnyAsync(ct);

        return !anotherOneExists;
    }
}
