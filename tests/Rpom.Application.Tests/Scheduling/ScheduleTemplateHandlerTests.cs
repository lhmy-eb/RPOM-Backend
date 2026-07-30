using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.ScheduleTemplates.CreateScheduleTemplate;
using Rpom.Application.ScheduleTemplates.DeleteScheduleTemplate;
using Rpom.Application.ScheduleTemplates.GetScheduleTemplate;
using Rpom.Application.ScheduleTemplates.ListScheduleTemplates;
using Rpom.Application.ScheduleTemplates.UpdateScheduleTemplate;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Scheduling;

public sealed class ScheduleTemplateHandlerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId;
    private int _shiftMorningId;
    private int _cashierRoleId;
    private int _cookRoleId;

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

        var now = DateTime.UtcNow;
        var mgrRole = new Role { Code = "MANAGER", Name = "Manager", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cashierRole = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cookRole = new Role { Code = "KITCHEN_STAFF", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "m", PasswordHash = "x", FullName = "Mgr", Role = mgrRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var morning = new Shift { Code = "S_MORNING", Name = "Ca sáng", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0), IsNextDay = false, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(mgrRole, cashierRole, cookRole, staff, morning);
        await _ctx.SaveChangesAsync();

        _staffId = staff.Id;
        _shiftMorningId = morning.Id;
        _cashierRoleId = cashierRole.Id;
        _cookRoleId = cookRole.Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private ICurrentStaff Staff()
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(_staffId);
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

    private static IConfigValueService Config(string? autoTemplateId)
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.ScheduleAutoGenerateTemplateId, Arg.Any<CancellationToken>())
            .Returns(autoTemplateId);
        return c;
    }

    [Fact]
    public async Task Create_WithValidLines_PersistsTemplateAndLines()
    {
        var handler = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var result = await handler.Handle(new CreateScheduleTemplate.Command(
            "Tuần chuẩn", "Mẫu mặc định",
            new[]
            {
                new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 2),
                new CreateScheduleTemplate.Line(1, _shiftMorningId, _cookRoleId, 1)
            }), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().HaveCount(2);
        (await _ctx.ScheduleTemplateLines.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Create_WithDuplicateLine_Fails()
    {
        var handler = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var result = await handler.Handle(new CreateScheduleTemplate.Command(
            "Bad", null,
            new[]
            {
                new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 2),
                new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 3)
            }), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScheduleTemplate.DuplicateLine");
    }

    [Fact]
    public async Task Update_ReplacesLines()
    {
        var create = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var created = await create.Handle(new CreateScheduleTemplate.Command(
            "T", null, new[] { new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 2) }),
            CancellationToken.None);
        int id = created.Value.Id;

        var update = new UpdateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var result = await update.Handle(new UpdateScheduleTemplate.Command(
            id, "T2", "desc", IsActive: false,
            new[]
            {
                new UpdateScheduleTemplate.Line(2, _shiftMorningId, _cookRoleId, 1),
                new UpdateScheduleTemplate.Line(3, _shiftMorningId, _cookRoleId, 1)
            }), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Name.Should().Be("T2");
        result.Value.IsActive.Should().BeFalse();
        result.Value.Lines.Should().HaveCount(2);
        (await _ctx.ScheduleTemplateLines.CountAsync(l => l.ScheduleTemplateId == id)).Should().Be(2);
        (await _ctx.ScheduleTemplates.FirstAsync(t => t.Id == id)).IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Update_UnknownId_NotFound()
    {
        var update = new UpdateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var result = await update.Handle(new UpdateScheduleTemplate.Command(
            999999, "x", null, IsActive: true,
            new[] { new UpdateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 1) }),
            CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScheduleTemplate.NotFound");
    }

    [Fact]
    public async Task Get_ReturnsTemplateWithLines()
    {
        var create = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var created = await create.Handle(new CreateScheduleTemplate.Command(
            "G", null, new[] { new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 2) }),
            CancellationToken.None);

        var handler = new GetScheduleTemplate.Handler(_ctx);
        var result = await handler.Handle(new GetScheduleTemplate.Query(created.Value.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Lines.Should().ContainSingle();
    }

    [Fact]
    public async Task List_ReturnsActiveTemplates()
    {
        var create = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        await create.Handle(new CreateScheduleTemplate.Command(
            "L1", null, new[] { new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 1) }),
            CancellationToken.None);

        var handler = new ListScheduleTemplates.Handler(_ctx);
        var result = await handler.Handle(new ListScheduleTemplates.Query(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Delete_SoftDeactivatesTemplate()
    {
        var create = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var created = await create.Handle(new CreateScheduleTemplate.Command(
            "D", null, new[] { new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 1) }),
            CancellationToken.None);
        int id = created.Value.Id;

        var del = new DeleteScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version(), Config(null));
        var result = await del.Handle(new DeleteScheduleTemplate.Command(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _ctx.ScheduleTemplates.FirstAsync(x => x.Id == id)).IsActive.Should().BeFalse();
    }

    [Fact]
    public async Task Delete_AutoTemplate_Fails()
    {
        var create = new CreateScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version());
        var created = await create.Handle(new CreateScheduleTemplate.Command(
            "Auto", null, new[] { new CreateScheduleTemplate.Line(1, _shiftMorningId, _cashierRoleId, 1) }),
            CancellationToken.None);
        int id = created.Value.Id;

        var del = new DeleteScheduleTemplate.Handler(_ctx, Staff(), Clock(), Version(), Config(id.ToString()));
        var result = await del.Handle(new DeleteScheduleTemplate.Command(id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ScheduleTemplate.IsAutoTemplate");
    }
}
