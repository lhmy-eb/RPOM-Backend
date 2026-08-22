using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Access;
using Rpom.Application.Configuration;
using Rpom.Domain.Configuration;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Seeding;

/// <summary>
///     Rules the ESSENTIAL layer must satisfy on its own — i.e. with Seed:Demo OFF.
///     A database seeded this way must be able to boot, authenticate, and take a payment.
/// </summary>
public sealed class EssentialSeedRulesTests(EssentialSeedFixture fixture) : IClassFixture<EssentialSeedFixture>
{
    private readonly SeedTestHost _host = fixture;

    private static readonly BootstrapUser[] HumanRoster =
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

    // ── Access catalog ────────────────────────────────────────────────────────

    [Fact] // R9 — a duplicate code crashes seeding on the unique index; this shipped once
    public async Task PermissionCodes_AreUnique()
    {
        var codes = await _host.Db.Permissions.Select(p => p.Code).ToListAsync();
        codes.Should().NotBeEmpty();
        codes.Should().OnlyHaveUniqueItems();
    }

    [Fact] // R9 — every seeded permission must be one the application knows about
    public async Task EveryPermissionCode_ExistsInTheApplicationCatalog()
    {
        var seeded = await _host.Db.Permissions.Select(p => p.Code).ToListAsync();
        var declared = typeof(Permissions)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet();

        seeded.Should().OnlyContain(c => declared.Contains(c));
    }

    [Fact] // R9 — page codes drive the ERP menu guard
    public async Task PageCodes_AreUniqueAndBelongToAModule()
    {
        var pages = await _host.Db.Pages.Select(p => new { p.Code, p.ModuleId }).ToListAsync();
        pages.Should().NotBeEmpty();
        pages.Select(p => p.Code).Should().OnlyHaveUniqueItems();

        var moduleIds = await _host.Db.Modules.Select(m => m.Id).ToListAsync();
        pages.Should().OnlyContain(p => moduleIds.Contains(p.ModuleId));
    }

    [Fact] // R9 — the six system roles must exist and be immutable
    public async Task SystemRoles_ExistAndAreFlaggedImmutable()
    {
        string[] expected =
        [
            Roles.Owner, Roles.Manager, Roles.Cashier,
            Roles.OrderStaff, Roles.KitchenStaff, Roles.AdminVendor
        ];

        var roles = await _host.Db.Roles
            .Where(r => expected.Contains(r.Code))
            .Select(r => new { r.Code, r.IsSystemRole })
            .ToListAsync();

        roles.Select(r => r.Code).Should().BeEquivalentTo(expected);
        roles.Should().OnlyContain(r => r.IsSystemRole);
    }

    [Fact] // without a usable Owner nobody can configure anything
    public async Task BootstrapRoster_HasExactUsersRolesNamesAndPassword()
    {
        string[] usernames = HumanRoster.Select(x => x.Username).ToArray();
        var actual = await _host.Db.StaffAccounts
            .Where(s => usernames.Contains(s.Username))
            .Select(s => new
            {
                s.Username,
                s.FullName,
                Role = s.Role.Code,
                s.PasswordHash,
                s.IsActive,
                s.IsLocked
            })
            .ToListAsync();

        actual.Should().HaveCount(HumanRoster.Length);
        foreach (BootstrapUser expected in HumanRoster)
        {
            var row = actual.Should().ContainSingle(x => x.Username == expected.Username).Subject;
            row.FullName.Should().Be(expected.FullName);
            row.Role.Should().Be(expected.Role);
            row.IsActive.Should().BeTrue();
            row.IsLocked.Should().BeFalse();
            BCrypt.Net.BCrypt.Verify("123", row.PasswordHash).Should().BeTrue(expected.Username);
        }
    }

    [Fact]
    public async Task BootstrapRoster_HasExactlyTheCanonicalRoleGrants()
    {
        foreach (BootstrapUser expected in HumanRoster)
        {
            int staffId = await _host.Db.StaffAccounts
                .Where(x => x.Username == expected.Username)
                .Select(x => x.Id)
                .SingleAsync();
            var permissions = await _host.Db.StaffAccountPermissions
                .Where(x => x.StaffAccountId == staffId)
                .Select(x => x.Permission.Code)
                .ToListAsync();
            var pages = await _host.Db.StaffAccountPageAccesses
                .Where(x => x.StaffAccountId == staffId)
                .Select(x => x.Page.Code)
                .ToListAsync();

            permissions.Should().BeEquivalentTo(RolePermissionDefaults.ForRole(expected.Role), expected.Username);
            pages.Should().BeEquivalentTo(RolePageDefaults.ForRole(expected.Role), expected.Username);
        }
    }

    [Fact]
    public async Task PrintService_HasOnlyServicePermissionAndNoPages()
    {
        int serviceId = await _host.Db.StaffAccounts
            .Where(x => x.Username == "print-service")
            .Select(x => x.Id)
            .SingleAsync();

        var permissions = await _host.Db.StaffAccountPermissions
            .Where(x => x.StaffAccountId == serviceId)
            .Select(x => x.Permission.Code)
            .ToListAsync();
        permissions.Should().Equal(Permissions.PrintServiceAccess);
        (await _host.Db.StaffAccountPageAccesses.CountAsync(x => x.StaffAccountId == serviceId))
            .Should().Be(0);
    }

    // ── System lookups ────────────────────────────────────────────────────────

    [Fact] // CreateCashPayment/CreateQrPayment resolve these exact codes or fail
    public async Task PaymentMethods_ContainTheCodesThePaymentFlowResolves()
    {
        var codes = await _host.Db.PaymentMethods.Where(p => p.IsActive).Select(p => p.Code).ToListAsync();
        codes.Should().Contain(PaymentMethodCodes.Cash);
        codes.Should().Contain(PaymentMethodCodes.Qr);
    }

    [Fact] // OpenCashDrawer requires a non-empty denomination count
    public async Task Denominations_ExistAndArePositive()
    {
        var values = await _host.Db.Denominations.Select(d => d.FaceValue).ToListAsync();
        values.Should().NotBeEmpty();
        values.Should().OnlyContain(v => v > 0);
        values.Should().OnlyHaveUniqueItems();
    }

    [Fact] // cash receive/payment vouchers reference these
    public async Task DocumentTypes_ExistWithUniqueCodes()
    {
        var codes = await _host.Db.DocumentTypes.Select(d => d.Code).ToListAsync();
        codes.Should().NotBeEmpty();
        codes.Should().OnlyHaveUniqueItems();
    }

    // ── Config & rounding ─────────────────────────────────────────────────────

    [Fact] // R10 — the stored string must parse as its declared type
    public async Task ConfigValues_ParseAsTheirDeclaredType()
    {
        var rows = await _host.Db.ConfigValues
            .Select(c => new { c.Code, c.Value, c.ValueType })
            .ToListAsync();
        rows.Should().NotBeEmpty();

        foreach (var r in rows.Where(x => !string.IsNullOrEmpty(x.Value)))
        {
            switch (r.ValueType)
            {
                case "BOOL":
                    bool.TryParse(r.Value, out _).Should().BeTrue($"{r.Code} is BOOL");
                    break;
                case "NUMBER":
                    decimal.TryParse(r.Value, System.Globalization.NumberStyles.Any,
                        System.Globalization.CultureInfo.InvariantCulture, out _)
                        .Should().BeTrue($"{r.Code} is NUMBER");
                    break;
                case "TIME":
                    TimeOnly.TryParse(r.Value, out _).Should().BeTrue($"{r.Code} is TIME");
                    break;
                case "TEXT":
                    break;
                default:
                    Assert.Fail($"{r.Code} has unknown ValueType '{r.ValueType}'");
                    break;
            }
        }
    }

    [Fact]
    public async Task TicketTableMode_DefaultsToQuickServiceExactlyOnce()
    {
        var rows = await _host.Db.ConfigValues
            .Where(x => x.Code == ConfigCodes.TicketAllowMultipleOpenTicketsPerTable)
            .ToListAsync();

        rows.Should().ContainSingle();
        rows[0].Value.Should().Be("true");
        rows[0].ValueType.Should().Be(ConfigValueType.Bool);
        rows[0].Group.Should().Be(ConfigGroup.TicketTable);
    }

    [Fact] // R10 — Money.Round resolves precision per key; all 14 must exist
    public async Task RoundingConfigs_CoverEveryKnownKeyWithSaneDigits()
    {
        var rows = await _host.Db.RoundingConfigs
            .Select(r => new { r.KeyCode, r.Digits })
            .ToListAsync();

        rows.Select(r => r.KeyCode).Should().BeEquivalentTo(RoundingKeys.Defaults.Keys);
        rows.Should().OnlyContain(r => r.Digits >= 0 && r.Digits <= 4);
    }

    // ── Layer boundary ────────────────────────────────────────────────────────

    [Fact] // with demo off, no demo data may leak in
    public async Task WithDemoOff_NoDemoDataIsSeeded()
    {
        (await _host.Db.Items.CountAsync()).Should().Be(0);
        (await _host.Db.Tickets.CountAsync()).Should().Be(0);
        (await _host.Db.Counters.CountAsync()).Should().Be(0);
        (await _host.Db.Areas.CountAsync()).Should().Be(0);
        (await _host.Db.Categories.CountAsync()).Should().Be(0);

        // Ten fixed human accounts plus the isolated Print Service account.
        (await _host.Db.StaffAccounts.CountAsync()).Should().Be(11);
    }

    [Fact]
    public async Task ExistingBootstrapUsername_IsATotalNoOpOnRerun()
    {
        await using var host = new SeedTestHost();
        await host.StartAsync(withDemo: false);

        var manager = await host.Db.StaffAccounts.SingleAsync(x => x.Username == "manager01");
        int inventoryViewId = await host.Db.Permissions
            .Where(x => x.Code == Permissions.InventoryView)
            .Select(x => x.Id)
            .SingleAsync();
        var grant = await host.Db.StaffAccountPermissions.SingleAsync(x =>
            x.StaffAccountId == manager.Id && x.PermissionId == inventoryViewId);
        host.Db.StaffAccountPermissions.Remove(grant);
        manager.FullName = "Tên đã sửa thủ công";
        manager.PasswordHash = BCrypt.Net.BCrypt.HashPassword("changed");
        int cashierRoleId = await host.Db.Roles
            .Where(x => x.Code == Roles.Cashier).Select(x => x.Id).SingleAsync();
        manager.RoleId = cashierRoleId;
        await host.Db.SaveChangesAsync();

        await host.SeedAgainAsync(withDemo: false);
        host.Db.ChangeTracker.Clear();

        var after = await host.Db.StaffAccounts.SingleAsync(x => x.Username == "manager01");
        after.FullName.Should().Be("Tên đã sửa thủ công");
        BCrypt.Net.BCrypt.Verify("changed", after.PasswordHash).Should().BeTrue();
        after.RoleId.Should().Be(cashierRoleId);
        (await host.Db.StaffAccountPermissions.AnyAsync(x =>
            x.StaffAccountId == after.Id && x.PermissionId == inventoryViewId)).Should().BeFalse();
    }

    [Fact] // R12 — running the seeders again must not duplicate anything
    public async Task SeedingTwice_IsIdempotent()
    {
        int perms = await _host.Db.Permissions.CountAsync();
        int pages = await _host.Db.Pages.CountAsync();
        int methods = await _host.Db.PaymentMethods.CountAsync();
        int staff = await _host.Db.StaffAccounts.CountAsync();
        int staffPermissions = await _host.Db.StaffAccountPermissions.CountAsync();
        int staffPages = await _host.Db.StaffAccountPageAccesses.CountAsync();
        int rounding = await _host.Db.RoundingConfigs.CountAsync();

        await _host.SeedAgainAsync(withDemo: false);

        (await _host.Db.Permissions.CountAsync()).Should().Be(perms);
        (await _host.Db.Pages.CountAsync()).Should().Be(pages);
        (await _host.Db.PaymentMethods.CountAsync()).Should().Be(methods);
        (await _host.Db.StaffAccounts.CountAsync()).Should().Be(staff);
        (await _host.Db.StaffAccountPermissions.CountAsync()).Should().Be(staffPermissions);
        (await _host.Db.StaffAccountPageAccesses.CountAsync()).Should().Be(staffPages);
        (await _host.Db.RoundingConfigs.CountAsync()).Should().Be(rounding);
    }

    private sealed record BootstrapUser(string Username, string FullName, string Role);
}
