using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Scheduling;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Schedules.AutoGenerateSchedule;
using Rpom.Application.Schedules.AutoPublishSchedule;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Scheduling;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Scheduling;

public sealed class ScheduleAutomationHandlerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _templateId;
    private int _shiftId;
    private int _roleId;

    // Fixed reference week so the tests are deterministic: 2026-07-20 is a Monday.
    private static readonly DateOnly ThisMonday = new(2026, 7, 20);
    private static readonly DateOnly NextMonday = new(2026, 7, 27);
    // Kind=Utc is required: the real IDateTimeProvider returns UTC and Npgsql rejects Unspecified
    // DateTimes for `timestamp with time zone` columns.
    private static readonly DateTime Monday0000 = ThisMonday.ToDateTime(new TimeOnly(0, 0), DateTimeKind.Utc);
    private static readonly DateTime Monday0900 = ThisMonday.ToDateTime(new TimeOnly(9, 0), DateTimeKind.Utc);
    private static readonly DateTime Saturday1900 = ThisMonday.AddDays(5).ToDateTime(new TimeOnly(19, 0), DateTimeKind.Utc);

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

        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Cashier A", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S", Name = "Ca sáng", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(role, staff, shift);
        await _ctx.SaveChangesAsync();
        _roleId = role.Id; _shiftId = shift.Id;

        var template = new ScheduleTemplate
        {
            Name = "Auto", IsActive = true, CreatedAt = now, UpdatedAt = now,
            Lines = { new ScheduleTemplateLine { DayOfWeek = 1, ShiftId = shift.Id, RoleId = role.Id, RequiredCount = 1 } }
        };
        _ctx.ScheduleTemplates.Add(template);
        await _ctx.SaveChangesAsync();
        _templateId = template.Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static IDateTimeProvider ClockAt(DateTime at)
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(at);
        return c;
    }

    private static IVersionService Version()
    {
        var v = Substitute.For<IVersionService>();
        v.BumpAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        return v;
    }

    private static IConfigValueService ConfigAuto(int? templateId, string runAt, string deadline = "SAT 18:00")
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.ScheduleAutoGenerateTemplateId, Arg.Any<CancellationToken>())
            .Returns(templateId?.ToString() ?? "");
        c.GetAsync(ConfigCodes.ScheduleAutoGenerateRunAt, Arg.Any<CancellationToken>()).Returns(runAt);
        c.GetAsync(ConfigCodes.ScheduleAutoPublishDeadline, Arg.Any<CancellationToken>()).Returns(deadline);
        c.GetAsync(ConfigCodes.ScheduleMaxShiftsPerDay, Arg.Any<CancellationToken>()).Returns("1");
        c.GetAsync(ConfigCodes.ScheduleMaxHoursPerWeek, Arg.Any<CancellationToken>()).Returns("48");
        c.GetAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, Arg.Any<CancellationToken>()).Returns("6");
        c.GetAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, Arg.Any<CancellationToken>()).Returns("12");
        return c;
    }

    private IScheduleDraftService Draft(IConfigValueService config) => new ScheduleDraftService(_ctx, config);

    private AutoGenerateSchedule.Handler AutoGen(DateTime at, IConfigValueService config) =>
        new(_ctx, ClockAt(at), Version(), Draft(config), config);

    private AutoPublishSchedule.Handler AutoPub(DateTime at, IConfigValueService config) =>
        new(_ctx, ClockAt(at), Version(), config);

    private async Task SeedNextWeekScheduleAsync(string status)
    {
        var now = DateTime.UtcNow;
        _ctx.Schedules.Add(new Schedule
        {
            WeekStartDate = NextMonday, Status = status, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = status == ScheduleStatus.Published ? now : null,
            CreatedAt = now, UpdatedAt = now,
            Assignments = { new ScheduleAssignment { WorkDate = NextMonday, ShiftId = _shiftId, RoleId = _roleId, CreatedAt = now, UpdatedAt = now } }
        });
        await _ctx.SaveChangesAsync();
    }

    // ---------- AutoGenerate ----------

    [Fact]
    public async Task AutoGenerate_BeforeRunAtMoment_Skips()
    {
        var config = ConfigAuto(_templateId, "TUE 00:00");
        var result = await AutoGen(Monday0000, config).Handle(new AutoGenerateSchedule.Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Generated.Should().BeFalse();
        (await _ctx.Schedules.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task AutoGenerate_PastRunAt_NoExisting_CreatesAutoDraftForNextWeek()
    {
        var config = ConfigAuto(_templateId, "MON 00:00");
        var result = await AutoGen(Monday0900, config).Handle(new AutoGenerateSchedule.Command(), CancellationToken.None);

        result.Value.Generated.Should().BeTrue();
        var s = await _ctx.Schedules.SingleAsync();
        s.GenerationType.Should().Be("AUTO");
        s.Status.Should().Be("DRAFT");
        s.WeekStartDate.Should().Be(NextMonday);
        (await _ctx.ScheduleAssignments.CountAsync(a => a.ScheduleId == s.Id)).Should().Be(1);
    }

    [Fact]
    public async Task AutoGenerate_WhenLiveScheduleExists_Skips()
    {
        await SeedNextWeekScheduleAsync(ScheduleStatus.Draft);

        var config = ConfigAuto(_templateId, "MON 00:00");
        var result = await AutoGen(Monday0900, config).Handle(new AutoGenerateSchedule.Command(), CancellationToken.None);

        result.Value.Generated.Should().BeFalse();
        (await _ctx.Schedules.CountAsync(s => s.Status != ScheduleStatus.Deleted)).Should().Be(1);
    }

    [Fact]
    public async Task AutoGenerate_NoAutoTemplateConfigured_Skips()
    {
        var config = ConfigAuto(null, "MON 00:00");
        var result = await AutoGen(Monday0900, config).Handle(new AutoGenerateSchedule.Command(), CancellationToken.None);

        result.Value.Generated.Should().BeFalse();
        (await _ctx.Schedules.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task AutoGenerate_IsIdempotent_SecondRunSkips()
    {
        var config = ConfigAuto(_templateId, "MON 00:00");
        await AutoGen(Monday0900, config).Handle(new AutoGenerateSchedule.Command(), CancellationToken.None);
        var second = await AutoGen(Monday0900, config).Handle(new AutoGenerateSchedule.Command(), CancellationToken.None);

        second.Value.Generated.Should().BeFalse();
        (await _ctx.Schedules.CountAsync()).Should().Be(1);
    }

    // ---------- AutoPublish ----------

    [Fact]
    public async Task AutoPublish_BeforeDeadline_Skips()
    {
        await SeedNextWeekScheduleAsync(ScheduleStatus.Draft);

        var config = ConfigAuto(_templateId, "MON 00:00", deadline: "SAT 18:00");
        var result = await AutoPub(Monday0900, config).Handle(new AutoPublishSchedule.Command(), CancellationToken.None);

        result.Value.Published.Should().BeFalse();
        (await _ctx.Schedules.SingleAsync()).Status.Should().Be("DRAFT");
    }

    [Fact]
    public async Task AutoPublish_PastDeadline_PublishesNextWeekDraft()
    {
        await SeedNextWeekScheduleAsync(ScheduleStatus.Draft);

        var config = ConfigAuto(_templateId, "MON 00:00", deadline: "SAT 18:00");
        var result = await AutoPub(Saturday1900, config).Handle(new AutoPublishSchedule.Command(), CancellationToken.None);

        result.Value.Published.Should().BeTrue();
        var s = await _ctx.Schedules.SingleAsync();
        s.Status.Should().Be("PUBLISHED");
        s.PublishedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task AutoPublish_AlreadyPublished_Skips()
    {
        await SeedNextWeekScheduleAsync(ScheduleStatus.Published);

        var config = ConfigAuto(_templateId, "MON 00:00", deadline: "SAT 18:00");
        var result = await AutoPub(Saturday1900, config).Handle(new AutoPublishSchedule.Command(), CancellationToken.None);

        result.Value.Published.Should().BeFalse();
        result.Value.Reason.Should().Be("Not a draft");
    }

    [Fact]
    public async Task AutoPublish_NoNextWeekSchedule_Skips()
    {
        var config = ConfigAuto(_templateId, "MON 00:00", deadline: "SAT 18:00");
        var result = await AutoPub(Saturday1900, config).Handle(new AutoPublishSchedule.Command(), CancellationToken.None);

        result.Value.Published.Should().BeFalse();
        result.Value.Reason.Should().Be("No schedule for next week");
    }
}
