using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Rpom.Application.Abstraction.Authentication;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Access;
using Rpom.Domain.Access;

namespace Rpom.Infrastructure.Database.Seeding.Essential;

/// <summary>
/// Creates the fixed human bootstrap roster once. An existing username is a strict
/// no-op: profile, password, role, permissions, and page access are never synchronized.
/// </summary>
public sealed class BootstrapStaffSeeder(
    IServiceScopeFactory serviceScopeFactory,
    ILogger<BootstrapStaffSeeder> logger)
{
    private const string BootstrapPassword = "123";

    private static readonly BootstrapUser[] Roster =
    [
        new("owner", "Chủ nhà hàng", Roles.Owner),
        new("admin", "Quản trị hệ thống", Roles.AdminVendor),
        new("manager01", "Nguyễn Minh Quân", Roles.Manager),
        new("manager02", "Trần Thu Hà", Roles.Manager),
        new("cashier01", "Lê Thảo Nguyên", Roles.Cashier),
        new("cashier02", "Phạm Ngọc Mai", Roles.Cashier),
        new("order01", "Nguyễn Hoàng Nam", Roles.OrderStaff),
        new("order02", "Trần Khánh Linh", Roles.OrderStaff),
        new("kitchen01", "Võ Đức Anh", Roles.KitchenStaff),
        new("kitchen02", "Đặng Minh Khoa", Roles.KitchenStaff)
    ];

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        IPasswordHasher passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();

        Dictionary<string, Role> roles = await db.Roles
            .Where(x => x.IsSystemRole)
            .ToDictionaryAsync(x => x.Code, cancellationToken);
        Dictionary<string, int> permissionIds = await db.Permissions
            .ToDictionaryAsync(x => x.Code, x => x.Id, cancellationToken);
        Dictionary<string, int> pageIds = await db.Pages
            .ToDictionaryAsync(x => x.Code, x => x.Id, cancellationToken);

        foreach (BootstrapUser row in Roster)
        {
            string normalizedUsername = row.Username.ToLowerInvariant();
            bool exists = await db.StaffAccounts
                .AnyAsync(x => x.Username.ToLower() == normalizedUsername, cancellationToken);
            if (exists)
            {
                continue;
            }

            if (!roles.TryGetValue(row.RoleCode, out Role? role))
            {
                throw new InvalidOperationException(
                    $"Role '{row.RoleCode}' was not seeded before bootstrap staff.");
            }

            IReadOnlyList<string> permissionCodes = RolePermissionDefaults.ForRole(row.RoleCode);
            IReadOnlyList<string> pageCodes = RolePageDefaults.ForRole(row.RoleCode);
            EnsureCodesExist("permission", row.RoleCode, permissionCodes, permissionIds.Keys);
            EnsureCodesExist("page", row.RoleCode, pageCodes, pageIds.Keys);

            DateTime now = clock.UtcNow;
            var account = new StaffAccount
            {
                Username = row.Username,
                PasswordHash = passwordHasher.Hash(BootstrapPassword),
                FullName = row.FullName,
                RoleId = role.Id,
                IsActive = true,
                IsLocked = false,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.StaffAccounts.Add(account);
            await db.SaveChangesAsync(cancellationToken);

            db.StaffAccountPermissions.AddRange(permissionCodes.Select(code =>
                new StaffAccountPermission
                {
                    StaffAccountId = account.Id,
                    PermissionId = permissionIds[code],
                    CreatedAt = now
                }));
            db.StaffAccountPageAccesses.AddRange(pageCodes.Select(code =>
                new StaffAccountPageAccess
                {
                    StaffAccountId = account.Id,
                    PageId = pageIds[code],
                    CreatedAt = now
                }));
            await db.SaveChangesAsync(cancellationToken);

            logger.LogInformation("Created bootstrap account '{Username}' with role '{Role}'.",
                row.Username, row.RoleCode);
        }
    }

    private static void EnsureCodesExist(
        string catalogName,
        string roleCode,
        IEnumerable<string> expected,
        IEnumerable<string> actual)
    {
        string[] missing = expected.Except(actual, StringComparer.Ordinal).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"Bootstrap role '{roleCode}' references missing {catalogName} codes: "
                + string.Join(", ", missing));
        }
    }

    private sealed record BootstrapUser(string Username, string FullName, string RoleCode);
}
