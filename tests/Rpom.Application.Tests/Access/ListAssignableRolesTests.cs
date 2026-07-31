using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Rpom.Application.Access;
using Rpom.Application.Access.ListAssignableRoles;
using Rpom.Domain.Access;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Access;

/// <summary>
///     The assignable-role list must hide the elevated roles (MANAGER, ADMIN_VENDOR) while still
///     offering every other active role, including custom ones the Owner creates.
/// </summary>
public sealed class ListAssignableRolesTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();
        await SeedRolesAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private async Task SeedRolesAsync()
    {
        var now = DateTime.UtcNow;
        (string Code, string Name, bool System, bool Active)[] specs =
        [
            (Roles.Owner,        "Owner",          true,  true),
            (Roles.Manager,      "Manager",        true,  true),
            (Roles.Cashier,      "Cashier",        true,  true),
            (Roles.OrderStaff,   "Order Staff",    true,  true),
            (Roles.KitchenStaff, "Kitchen Staff",  true,  true),
            (Roles.AdminVendor,  "Admin (Vendor)", true,  true),
            ("SHIFT_LEAD",       "Trưởng ca",      false, true),   // custom → must be offered
            ("OLD_ROLE",         "Vai trò cũ",     false, false),  // inactive → must be hidden
        ];

        foreach (var (code, name, system, active) in specs)
        {
            _ctx.Roles.Add(new Role
            {
                Code = code, Name = name, IsSystemRole = system, IsActive = active,
                CreatedAt = now, UpdatedAt = now,
            });
        }
        await _ctx.SaveChangesAsync();
    }

    private async Task<IReadOnlyList<string>> AssignableCodesAsync()
    {
        var result = await new ListAssignableRoles.Handler(_ctx)
            .Handle(new ListAssignableRoles.Query(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        return result.Value.Roles.Select(r => r.Code).ToList();
    }

    [Fact] // the whole point of the endpoint
    public async Task ExcludesManagerAndAdminVendor()
    {
        var codes = await AssignableCodesAsync();

        codes.Should().NotContain(Roles.Manager);
        codes.Should().NotContain(Roles.AdminVendor);
    }

    [Fact] // everything else must still be offered
    public async Task IncludesTheRemainingOperationalRoles()
    {
        var codes = await AssignableCodesAsync();

        codes.Should().Contain(Roles.Owner);
        codes.Should().Contain(Roles.Cashier);
        codes.Should().Contain(Roles.OrderStaff);
        codes.Should().Contain(Roles.KitchenStaff);
    }

    [Fact] // a new custom role becomes assignable without touching this handler
    public async Task IncludesCustomRoles()
    {
        var codes = await AssignableCodesAsync();
        codes.Should().Contain("SHIFT_LEAD");
    }

    [Fact] // a deactivated role must not be offered
    public async Task ExcludesInactiveRoles()
    {
        var codes = await AssignableCodesAsync();
        codes.Should().NotContain("OLD_ROLE");
    }

    [Fact] // guards the exact expected set, so an accidental filter change is caught
    public async Task ReturnsExactlyTheExpectedSet()
    {
        var codes = await AssignableCodesAsync();

        codes.Should().BeEquivalentTo([
            Roles.Owner, Roles.Cashier, Roles.OrderStaff, Roles.KitchenStaff, "SHIFT_LEAD"
        ]);
    }

    [Fact] // the full list stays complete — this endpoint must not have narrowed it
    public async Task DoesNotAffectTheFullRoleList()
    {
        int total = await _ctx.Roles.CountAsync(r => r.IsActive);
        total.Should().Be(7, "all active roles remain in the table; only this query filters");
    }
}
