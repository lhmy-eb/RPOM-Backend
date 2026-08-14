using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Rpom.Application.Abstraction.Authentication;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Access;
using Rpom.Domain.Access;

namespace Rpom.Infrastructure.Database.Seeding.Essential;

/// <summary>Creates the isolated Print Service account once with exactly one API scope.</summary>
public sealed class PrintServiceAccountSeeder(
    IServiceScopeFactory serviceScopeFactory,
    IOptions<BootstrapOptions> bootstrapOptions,
    ILogger<PrintServiceAccountSeeder> logger)
{
    private readonly BootstrapOptions _bootstrap = bootstrapOptions.Value;

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_bootstrap.PrintServicePassword))
        {
            logger.LogWarning("Bootstrap.PrintServicePassword is empty; Print Service account was not seeded.");
            return;
        }

        using IServiceScope scope = serviceScopeFactory.CreateScope();
        ApplicationDbContext db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string normalizedUsername = _bootstrap.PrintServiceUsername.ToLowerInvariant();
        bool exists = await db.StaffAccounts
            .AnyAsync(x => x.Username.ToLower() == normalizedUsername, cancellationToken);
        if (exists)
        {
            return;
        }

        Role role = await db.Roles.SingleOrDefaultAsync(
                        x => x.Code == Roles.AdminVendor, cancellationToken)
                    ?? throw new InvalidOperationException(
                        "ADMIN_VENDOR role was not seeded before Print Service account.");
        int permissionId = await db.Permissions
            .Where(x => x.Code == Permissions.PrintServiceAccess)
            .Select(x => x.Id)
            .SingleOrDefaultAsync(cancellationToken);
        if (permissionId == 0)
        {
            throw new InvalidOperationException(
                "print:service_access permission was not seeded before Print Service account.");
        }

        IPasswordHasher passwordHasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
        IDateTimeProvider clock = scope.ServiceProvider.GetRequiredService<IDateTimeProvider>();
        DateTime now = clock.UtcNow;
        var account = new StaffAccount
        {
            Username = _bootstrap.PrintServiceUsername,
            PasswordHash = passwordHasher.Hash(_bootstrap.PrintServicePassword),
            FullName = "Print Service",
            RoleId = role.Id,
            IsActive = true,
            IsLocked = false,
            CreatedAt = now,
            UpdatedAt = now
        };
        db.StaffAccounts.Add(account);
        await db.SaveChangesAsync(cancellationToken);

        db.StaffAccountPermissions.Add(new StaffAccountPermission
        {
            StaffAccountId = account.Id,
            PermissionId = permissionId,
            CreatedAt = now
        });
        await db.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Created isolated Print Service account '{Username}'.",
            _bootstrap.PrintServiceUsername);
    }
}
