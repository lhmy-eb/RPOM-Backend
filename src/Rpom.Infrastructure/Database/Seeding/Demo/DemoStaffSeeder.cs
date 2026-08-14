using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Rpom.Application.Access;
using Rpom.Domain.Access;

namespace Rpom.Infrastructure.Database.Seeding.Demo;

/// <summary>
/// Creates the extended demo roster. Grants are applied only to accounts inserted by
/// the current invocation, so existing bootstrap or manually managed users are untouched.
/// </summary>
public sealed class DemoStaffSeeder(IServiceScopeFactory serviceScopeFactory)
{
    private const int BcryptWorkFactor = 12;

    public async Task SeedAsync(CancellationToken ct = default)
    {
        using IServiceScope scope = serviceScopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        DateTime now = DateTime.UtcNow;
        var existingUsernames = (await db.StaffAccounts
                .Select(x => x.Username)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> roleIds = await db.Roles
            .ToDictionaryAsync(x => x.Code, x => x.Id, ct);

        var accounts = new List<(string Username, string Password, string FullName, string Role)>();
        void AddBatch(string prefix, int count, string fullNamePrefix, string role)
        {
            for (int i = 1; i <= count; i++)
            {
                accounts.Add(($"{prefix}{i:D2}", "123", $"{fullNamePrefix} {i:D2}", role));
            }
        }

        AddBatch("cashier", 10, "Thu ngân", Roles.Cashier);
        AddBatch("order", 10, "Phục vụ", Roles.OrderStaff);
        AddBatch("kitchen", 10, "Đầu bếp", Roles.KitchenStaff);
        AddBatch("manager", 3, "Quản lý", Roles.Manager);
        accounts.Add(("owner01", "123", "Chủ nhà hàng", Roles.Owner));

        var inserted = new List<(StaffAccount Account, string Role)>();
        foreach ((string username, string password, string fullName, string role) in accounts)
        {
            if (existingUsernames.Contains(username) || !roleIds.TryGetValue(role, out int roleId))
            {
                continue;
            }

            var account = new StaffAccount
            {
                Username = username,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(password, BcryptWorkFactor),
                FullName = fullName,
                RoleId = roleId,
                IsActive = true,
                IsLocked = false,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.StaffAccounts.Add(account);
            inserted.Add((account, role));
            existingUsernames.Add(username);
        }

        const string placeholderHash = "$2a$11$dummyhashfordemoseederonly";
        var fixtures = new (string Username, string FullName, string Role)[]
        {
            ("manager", "Nguyễn Quản Lý", Roles.Manager),
            ("thungan1", "Trần Thu Ngân", Roles.Cashier),
            ("phucvu1", "Lê Phục Vụ", Roles.OrderStaff),
            ("phucvu2", "Phạm Văn Bếp", Roles.KitchenStaff)
        };
        foreach ((string username, string fullName, string role) in fixtures)
        {
            if (existingUsernames.Contains(username) || !roleIds.TryGetValue(role, out int roleId))
            {
                continue;
            }

            var account = new StaffAccount
            {
                Username = username,
                PasswordHash = placeholderHash,
                FullName = fullName,
                RoleId = roleId,
                IsActive = true,
                IsLocked = false,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.StaffAccounts.Add(account);
            inserted.Add((account, role));
            existingUsernames.Add(username);
        }

        await db.SaveChangesAsync(ct);

        Dictionary<string, int> permissionIds = await db.Permissions
            .ToDictionaryAsync(x => x.Code, x => x.Id, ct);
        Dictionary<string, int> pageIds = await db.Pages
            .ToDictionaryAsync(x => x.Code, x => x.Id, ct);

        foreach ((StaffAccount account, string role) in inserted)
        {
            foreach (string code in RolePermissionDefaults.ForRole(role))
            {
                if (!permissionIds.TryGetValue(code, out int permissionId))
                {
                    continue;
                }

                db.StaffAccountPermissions.Add(new StaffAccountPermission
                {
                    StaffAccountId = account.Id,
                    PermissionId = permissionId,
                    CreatedAt = now
                });
            }

            foreach (string code in RolePageDefaults.ForRole(role))
            {
                if (!pageIds.TryGetValue(code, out int pageId))
                {
                    continue;
                }

                db.StaffAccountPageAccesses.Add(new StaffAccountPageAccess
                {
                    StaffAccountId = account.Id,
                    PageId = pageId,
                    CreatedAt = now
                });
            }
        }

        await db.SaveChangesAsync(ct);
    }
}
