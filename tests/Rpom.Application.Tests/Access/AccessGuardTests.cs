using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Authorization;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Access;
using Rpom.Application.Access.SetStaffPermissions;
using Rpom.Application.Access.UpdateStaffAccount;
using Rpom.Domain.Access;
using Rpom.Infrastructure.Authorization;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Access;

/// <summary>
///     Guards that stop the access module from being turned against itself: role escalation,
///     self-granted permissions, locking every administrator out, and a deactivated account
///     whose token has not expired yet.
/// </summary>
public sealed class AccessGuardTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private int _ownerRoleId;
    private int _cashierRoleId;
    private int _ownerStaffId;
    private int _managerStaffId;
    private int _cashierStaffId;
    private int _assignPermissionId;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        DateTime now = DateTime.UtcNow;
        var ownerRole = new Role { Code = Roles.Owner, Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cashierRole = new Role { Code = Roles.Cashier, Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };

        var owner = new StaffAccount { Username = "owner", PasswordHash = "x", FullName = "Owner", Role = ownerRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        // Manager-by-duty, not by role code: holds permission:assign but is a Cashier role, which
        // is exactly the account that must not be able to promote itself.
        var manager = new StaffAccount { Username = "manager", PasswordHash = "x", FullName = "Manager", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var cashier = new StaffAccount { Username = "cashier01", PasswordHash = "x", FullName = "Cashier", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };

        var group = new PermissionGroup { Code = "access", Name = "Access", DisplayOrder = 1 };
        var permAssign = new Permission { Code = Permissions.PermissionAssign, Name = "Assign permissions", PermissionGroup = group, DisplayOrder = 1 };
        var permOpen = new Permission { Code = Permissions.TicketOpen, Name = "Open ticket", PermissionGroup = group, DisplayOrder = 2 };

        _ctx.AddRange(ownerRole, cashierRole, owner, manager, cashier, group, permAssign, permOpen);
        await _ctx.SaveChangesAsync();

        _ownerRoleId = ownerRole.Id;
        _cashierRoleId = cashierRole.Id;
        _ownerStaffId = owner.Id;
        _managerStaffId = manager.Id;
        _cashierStaffId = cashier.Id;
        _assignPermissionId = permAssign.Id;

        // Only `manager` holds permission:assign — it is the last door back in.
        _ctx.StaffAccountPermissions.Add(new StaffAccountPermission
        {
            StaffAccountId = manager.Id, PermissionId = permAssign.Id, CreatedAt = now
        });
        _ctx.StaffAccountPermissions.Add(new StaffAccountPermission
        {
            StaffAccountId = manager.Id, PermissionId = permOpen.Id, CreatedAt = now
        });
        await _ctx.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    // ----- Role escalation -------------------------------------------------

    [Fact]
    public async Task UpdateStaffAccount_NonOwnerAssigningOwnerRole_Fails()
    {
        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_managerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_managerStaffId, "Manager", null, null, _ownerRoleId, true, false),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Access.RoleNotAssignable");

        var reloaded = await _ctx.StaffAccounts.AsNoTracking().FirstAsync(x => x.Id == _managerStaffId);
        reloaded.RoleId.Should().Be(_cashierRoleId);
    }

    [Fact]
    public async Task UpdateStaffAccount_OwnerAssigningOwnerRole_Succeeds()
    {
        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_cashierStaffId, "Cashier", null, null, _ownerRoleId, true, false),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var reloaded = await _ctx.StaffAccounts.AsNoTracking().FirstAsync(x => x.Id == _cashierStaffId);
        reloaded.RoleId.Should().Be(_ownerRoleId);
    }

    [Fact]
    public async Task UpdateStaffAccount_NonOwnerKeepingExistingElevatedRole_Succeeds()
    {
        // Editing an Owner's phone number must not be blocked just because the role field
        // still reads OWNER — the guard fires on CHANGING to an elevated role, not on keeping one.
        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_managerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_ownerStaffId, "Owner Renamed", "0901234567", null, _ownerRoleId, true, false),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var reloaded = await _ctx.StaffAccounts.AsNoTracking().FirstAsync(x => x.Id == _ownerStaffId);
        reloaded.FullName.Should().Be("Owner Renamed");
    }

    [Fact]
    public async Task UpdateStaffAccount_NonElevatedRoleChange_StillSucceeds()
    {
        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_managerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_cashierStaffId, "Cashier", null, null, _cashierRoleId, true, false),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    // ----- Last permission administrator ------------------------------------

    [Fact]
    public async Task UpdateStaffAccount_DeactivatingLastPermissionAdmin_Fails()
    {
        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_managerStaffId, "Manager", null, null, _cashierRoleId, false, false),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Access.LastPermissionAdmin");

        var reloaded = await _ctx.StaffAccounts.AsNoTracking().FirstAsync(x => x.Id == _managerStaffId);
        reloaded.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task UpdateStaffAccount_LockingLastPermissionAdmin_Fails()
    {
        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_managerStaffId, "Manager", null, null, _cashierRoleId, true, true),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Access.LastPermissionAdmin");
    }

    [Fact]
    public async Task UpdateStaffAccount_DeactivatingAdmin_SucceedsWhenAnotherAdminRemains()
    {
        await GrantAssignPermissionToOwnerAsync();

        var handler = new UpdateStaffAccount.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new UpdateStaffAccount.Command(_managerStaffId, "Manager", null, null, _cashierRoleId, false, false),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task SetStaffPermissions_RemovingAssignFromLastAdmin_Fails()
    {
        var handler = new SetStaffPermissions.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new SetStaffPermissions.Command(_managerStaffId, Array.Empty<string>()),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Access.LastPermissionAdmin");

        List<string> stillGranted = await _ctx.StaffAccountPermissions
            .Where(x => x.StaffAccountId == _managerStaffId)
            .Select(x => x.Permission.Code)
            .ToListAsync();
        stillGranted.Should().Contain(Permissions.PermissionAssign);
    }

    [Fact]
    public async Task SetStaffPermissions_RemovingAssign_SucceedsWhenAnotherAdminRemains()
    {
        await GrantAssignPermissionToOwnerAsync();

        var handler = new SetStaffPermissions.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new SetStaffPermissions.Command(_managerStaffId, new[] { Permissions.TicketOpen }),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        List<string> granted = await _ctx.StaffAccountPermissions
            .Where(x => x.StaffAccountId == _managerStaffId)
            .Select(x => x.Permission.Code)
            .ToListAsync();
        granted.Should().BeEquivalentTo(new[] { Permissions.TicketOpen });
    }

    [Fact]
    public async Task SetStaffPermissions_KeepingAssign_SucceedsForLastAdmin()
    {
        var handler = new SetStaffPermissions.Handler(_ctx, Staff(_ownerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new SetStaffPermissions.Command(_managerStaffId, new[] { Permissions.PermissionAssign }),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    // ----- Self-service permission editing -----------------------------------

    [Fact]
    public async Task SetStaffPermissions_OnSelf_Fails()
    {
        var handler = new SetStaffPermissions.Handler(_ctx, Staff(_managerStaffId), Clock(), Version());

        var result = await handler.Handle(
            new SetStaffPermissions.Command(
                _managerStaffId,
                new[] { Permissions.PermissionAssign, Permissions.TicketOpen }),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Access.CannotEditOwnPermissions");
    }

    // ----- Account state is re-checked on every request -----------------------

    [Fact]
    public async Task PermissionService_ActiveAccount_ReturnsGrantedPermissions()
    {
        var service = new PermissionService(_ctx);

        var result = await service.GetUserPermissionsAsync(_managerStaffId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Permissions.Should().Contain(Permissions.PermissionAssign);
    }

    [Fact]
    public async Task PermissionService_DeactivatedAccount_ReturnsNoPermissions()
    {
        StaffAccount manager = await _ctx.StaffAccounts.FirstAsync(x => x.Id == _managerStaffId);
        manager.IsActive = false;
        await _ctx.SaveChangesAsync();

        var service = new PermissionService(_ctx);

        var result = await service.GetUserPermissionsAsync(_managerStaffId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Permissions.Should().BeEmpty();
    }

    [Fact]
    public async Task PermissionService_LockedAccount_ReturnsNoPermissions()
    {
        StaffAccount manager = await _ctx.StaffAccounts.FirstAsync(x => x.Id == _managerStaffId);
        manager.IsLocked = true;
        await _ctx.SaveChangesAsync();

        var service = new PermissionService(_ctx);

        var result = await service.GetUserPermissionsAsync(_managerStaffId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Permissions.Should().BeEmpty();
    }

    // ----- Helpers -----------------------------------------------------------

    private async Task GrantAssignPermissionToOwnerAsync()
    {
        _ctx.StaffAccountPermissions.Add(new StaffAccountPermission
        {
            StaffAccountId = _ownerStaffId,
            PermissionId = _assignPermissionId,
            CreatedAt = DateTime.UtcNow
        });
        await _ctx.SaveChangesAsync();
    }

    private static ICurrentStaff Staff(int id)
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(id);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }

    private static IVersionService Version()
    {
        var v = Substitute.For<IVersionService>();
        v.BumpAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        return v;
    }
}
