using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Access.CreateRole;
using Rpom.Application.Access.DeleteRole;
using Rpom.Application.Access.UpdateRole;
using Rpom.Domain.Access;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Access;

/// <summary>
/// Integration coverage for custom-role CRUD (FR-OWN-10) against a real Postgres container.
/// System roles must stay immutable — no update, no delete.
/// </summary>
public sealed class RoleManagementTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private int _staffId;
    private int _systemRoleId;
    private int _customRoleId;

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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var systemRole = new Role { Code = "OWNER", Name = "Owner", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var customRole = new Role { Code = "SHIFT_LEAD", Name = "Trưởng ca", IsSystemRole = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount
        {
            Username = "owner", PasswordHash = "x", FullName = "Owner",
            Role = systemRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now,
        };
        _ctx.AddRange(systemRole, customRole, staff);
        await _ctx.SaveChangesAsync();
        _staffId = staff.Id;
        _systemRoleId = systemRole.Id;
        _customRoleId = customRole.Id;
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
        return s;
    }

    private IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(DateTime.UtcNow);
        return c;
    }

    private CreateRole.Handler CreateHandler() => new(_ctx, Staff(), Clock());
    private UpdateRole.Handler UpdateHandler() => new(_ctx, Staff(), Clock());
    private DeleteRole.Handler DeleteHandler() => new(_ctx, Staff(), Clock());

    [Fact]
    public async Task CreateRole_CreatesNonSystemRole_UppercasesCode()
    {
        var result = await CreateHandler()
            .Handle(new CreateRole.Command("waiter_lead", "Trưởng bàn", "Phụ trách khu"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Code.Should().Be("WAITER_LEAD");

        var role = await _ctx.Roles.AsNoTracking().FirstAsync(r => r.Id == result.Value.Id);
        role.IsSystemRole.Should().BeFalse();
        role.IsActive.Should().BeTrue();
    }

    [Fact]
    public async Task CreateRole_DuplicateCode_Fails()
    {
        var result = await CreateHandler()
            .Handle(new CreateRole.Command("SHIFT_LEAD", "Khác", null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Role.CodeTaken");
    }

    [Theory]
    [InlineData("HAS SPACE")]
    [InlineData("1LEADING_DIGIT")]   // must start with a letter
    [InlineData("")]
    public void CreateValidator_RejectsBadCode(string code)
        => new CreateRole.Validator()
            .Validate(new CreateRole.Command(code, "Name", null))
            .IsValid.Should().BeFalse();

    [Fact] // lowercase is accepted at the validator (the handler normalizes it to UPPER)
    public void CreateValidator_AcceptsLowercase()
        => new CreateRole.Validator()
            .Validate(new CreateRole.Command("waiter_lead", "Name", null))
            .IsValid.Should().BeTrue();

    [Fact]
    public async Task UpdateRole_RenamesCustomRole()
    {
        var result = await UpdateHandler()
            .Handle(new UpdateRole.Command(_customRoleId, "Trưởng ca mới", "mô tả"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var role = await _ctx.Roles.AsNoTracking().FirstAsync(r => r.Id == _customRoleId);
        role.Name.Should().Be("Trưởng ca mới");
        role.Description.Should().Be("mô tả");
    }

    [Fact]
    public async Task UpdateRole_SystemRole_IsRejected()
    {
        var result = await UpdateHandler()
            .Handle(new UpdateRole.Command(_systemRoleId, "Chủ quán", null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Role.SystemRoleImmutable");

        var role = await _ctx.Roles.AsNoTracking().FirstAsync(r => r.Id == _systemRoleId);
        role.Name.Should().Be("Owner"); // unchanged
    }

    [Fact]
    public async Task DeleteRole_UnreferencedCustomRole_Succeeds()
    {
        var created = await CreateHandler()
            .Handle(new CreateRole.Command("TEMP_ROLE", "Tạm", null), CancellationToken.None);

        var result = await DeleteHandler().Handle(new DeleteRole.Command(created.Value.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _ctx.Roles.AnyAsync(r => r.Id == created.Value.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteRole_SystemRole_IsRejected()
    {
        var result = await DeleteHandler().Handle(new DeleteRole.Command(_systemRoleId), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Role.SystemRoleImmutable");
    }

    [Fact]
    public async Task DeleteRole_ReferencedByAccount_Fails()
    {
        // The seeded owner staff references the system role; move it onto the custom role first so
        // the custom role becomes referenced, then attempt delete.
        var staff = await _ctx.StaffAccounts.FirstAsync(s => s.Id == _staffId);
        staff.RoleId = _customRoleId;
        await _ctx.SaveChangesAsync();

        var result = await DeleteHandler().Handle(new DeleteRole.Command(_customRoleId), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Error.Code.Should().Be("Role.InUse");
    }
}
