using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Access;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Seeding;

/// <summary>
///     Rules the ESSENTIAL layer must satisfy on its own — i.e. with Seed:Demo OFF.
///     A database seeded this way must be able to boot, authenticate, and take a payment.
/// </summary>
public sealed class EssentialSeedRulesTests(EssentialSeedFixture fixture) : IClassFixture<EssentialSeedFixture>
{
    private readonly SeedTestHost _host = fixture;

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
    public async Task BootstrapOwner_ExistsAndCanAuthenticate()
    {
        var owner = await _host.Db.StaffAccounts
            .Where(s => s.Username == "owner")
            .Select(s => new { s.PasswordHash, s.IsActive, s.IsLocked, RoleCode = s.Role.Code })
            .FirstOrDefaultAsync();

        owner.Should().NotBeNull();
        owner!.IsActive.Should().BeTrue();
        owner.IsLocked.Should().BeFalse();
        owner.RoleCode.Should().Be(Roles.Owner);
        BCrypt.Net.BCrypt.Verify("Bootstrap!123", owner.PasswordHash).Should().BeTrue();
    }

    [Fact] // the Owner must be able to reach every screen and action
    public async Task BootstrapOwner_HoldsEveryPermission()
    {
        int ownerId = await _host.Db.StaffAccounts
            .Where(s => s.Username == "owner").Select(s => s.Id).FirstAsync();

        int total = await _host.Db.Permissions.CountAsync();
        int granted = await _host.Db.StaffAccountPermissions.CountAsync(p => p.StaffAccountId == ownerId);

        granted.Should().Be(total);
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

        // Only the bootstrap Owner — the 38-account demo roster must not appear.
        (await _host.Db.StaffAccounts.CountAsync()).Should().Be(1);
    }

    [Fact] // R12 — running the seeders again must not duplicate anything
    public async Task SeedingTwice_IsIdempotent()
    {
        int perms = await _host.Db.Permissions.CountAsync();
        int pages = await _host.Db.Pages.CountAsync();
        int methods = await _host.Db.PaymentMethods.CountAsync();
        int staff = await _host.Db.StaffAccounts.CountAsync();
        int rounding = await _host.Db.RoundingConfigs.CountAsync();

        await _host.SeedAgainAsync(withDemo: false);

        (await _host.Db.Permissions.CountAsync()).Should().Be(perms);
        (await _host.Db.Pages.CountAsync()).Should().Be(pages);
        (await _host.Db.PaymentMethods.CountAsync()).Should().Be(methods);
        (await _host.Db.StaffAccounts.CountAsync()).Should().Be(staff);
        (await _host.Db.RoundingConfigs.CountAsync()).Should().Be(rounding);
    }
}
