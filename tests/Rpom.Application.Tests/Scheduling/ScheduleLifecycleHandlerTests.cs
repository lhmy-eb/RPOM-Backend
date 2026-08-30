using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Scheduling;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling;
using Rpom.Application.Schedules.EditScheduleAssignment;
using Rpom.Application.Schedules.EditScheduleAssignmentsBatch;
using Rpom.Application.Schedules.DuplicateSchedule;
using Rpom.Application.Schedules.GenerateSchedule;
using Rpom.Application.Schedules.GetMySchedule;
using Rpom.Application.Schedules.GetSchedule;
using Rpom.Application.Schedules.ListSchedules;
using Rpom.Application.Schedules.PreviewScheduleAssignment;
using Rpom.Application.Schedules.PublishSchedule;
using Rpom.Application.Schedules.ScrapSchedule;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Scheduling;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Scheduling;

public sealed class ScheduleLifecycleHandlerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffId;          // manager (actor)
    private int _cashierStaffId;
    private int _cookStaffId;
    private int _shiftMorningId;
    private int _cashierRoleId;
    private int _templateId;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        // ConcurrencyVersionInterceptor mirrors production (DependencyInjection.cs registers it on the
        // DbContext): without it ScheduleAssignment.Version never bumps and optimistic locking is untested.
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new ConcurrencyVersionInterceptor())
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        var now = DateTime.UtcNow;
        var mgrRole = new Role { Code = "MANAGER", Name = "Manager", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cashierRole = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cookRole = new Role { Code = "KITCHEN_STAFF", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var mgr = new StaffAccount { Username = "m", PasswordHash = "x", FullName = "Mgr", Role = mgrRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var cashier = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Cashier A", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var cook = new StaffAccount { Username = "k", PasswordHash = "x", FullName = "Cook A", Role = cookRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var morning = new Shift { Code = "S_MORNING", Name = "Ca sáng", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0), IsNextDay = false, IsActive = true, CreatedAt = now, UpdatedAt = now };

        _ctx.AddRange(mgrRole, cashierRole, cookRole, mgr, cashier, cook, morning);
        await _ctx.SaveChangesAsync();

        _staffId = mgr.Id;
        _cashierStaffId = cashier.Id;
        _cookStaffId = cook.Id;
        _shiftMorningId = morning.Id;
        _cashierRoleId = cashierRole.Id;

        // Template: Monday morning needs 1 cashier.
        var template = new ScheduleTemplate
        {
            Name = "T", IsActive = true, CreatedAt = now, UpdatedAt = now,
            Lines =
            {
                new ScheduleTemplateLine
                {
                    DayOfWeek = 1, ShiftId = morning.Id, RoleId = cashierRole.Id, RequiredCount = 1
                }
            }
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

    private ICurrentStaff Staff() => StaffAs(_staffId);

    private static ICurrentStaff StaffAs(int id)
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

    private static IDateTimeProvider ClockAt(DateTime at)
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(at);
        return c;
    }

    private static IVersionService Version()
    {
        var v = Substitute.For<IVersionService>();
        v.BumpAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        return v;
    }

    /// <summary>C1–C4 defaults, resolved through the GetIntAsync extension over GetAsync.</summary>
    private static IConfigValueService ConfigPolicy() => ConfigPolicy(48);

    private static IConfigValueService ConfigPolicy(int maxHoursPerWeek)
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.ScheduleMaxShiftsPerDay, Arg.Any<CancellationToken>()).Returns("1");
        c.GetAsync(ConfigCodes.ScheduleMaxHoursPerWeek, Arg.Any<CancellationToken>()).Returns(maxHoursPerWeek.ToString());
        c.GetAsync(ConfigCodes.ScheduleMaxConsecutiveWorkDays, Arg.Any<CancellationToken>()).Returns("6");
        c.GetAsync(ConfigCodes.ScheduleMinRestHoursBetweenShifts, Arg.Any<CancellationToken>()).Returns("12");
        c.GetAsync(ConfigCodes.SchedulePublishedEditLeadTimeHours, Arg.Any<CancellationToken>()).Returns("24");
        return c;
    }

    /// <summary>Real draft service (P4 refactor) so the greedy fill is exercised end-to-end.</summary>
    private IScheduleDraftService Draft() => new ScheduleDraftService(_ctx, ConfigPolicy());

    private GenerateSchedule.Handler Gen() =>
        new(_ctx, Staff(), Clock(), Version(), Draft());

    private DuplicateSchedule.Handler Dup() =>
        new(_ctx, Staff(), Clock(), Version());

    private static DateOnly NextMon => ScheduleWeek.NextMonday(DateOnly.FromDateTime(DateTime.UtcNow));
    private static DateOnly WeekAfterNext => NextMon.AddDays(7);

    [Fact]
    public async Task Generate_CreatesDraftWithMaterializedSlots()
    {
        var result = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("DRAFT");
        (await _ctx.ScheduleAssignments.CountAsync(a => a.ScheduleId == result.Value.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Duplicate_CopiesAssignmentsToTargetWeek_KeepingStaff()
    {
        var source = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        var srcSlots = await _ctx.ScheduleAssignments
            .Where(a => a.ScheduleId == source.Value.Id).OrderBy(a => a.WorkDate).ToListAsync();

        var result = await Dup().Handle(new DuplicateSchedule.Command(source.Value.Id, WeekAfterNext), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("DRAFT");
        result.Value.WeekStartDate.Should().Be(WeekAfterNext);
        result.Value.AssignmentCount.Should().Be(srcSlots.Count);

        var newSlots = await _ctx.ScheduleAssignments
            .Where(a => a.ScheduleId == result.Value.Id).OrderBy(a => a.WorkDate).ToListAsync();
        newSlots.Should().HaveCount(srcSlots.Count);
        for (int i = 0; i < srcSlots.Count; i++)
        {
            // Same weekday, staff, shift, role — but shifted a week forward.
            newSlots[i].WorkDate.Should().Be(srcSlots[i].WorkDate.AddDays(7));
            newSlots[i].StaffAccountId.Should().Be(srcSlots[i].StaffAccountId);
            newSlots[i].ShiftId.Should().Be(srcSlots[i].ShiftId);
            newSlots[i].RoleId.Should().Be(srcSlots[i].RoleId);
        }
    }

    [Fact]
    public async Task Duplicate_TargetWeekAlreadyHasSchedule_Fails()
    {
        var source = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        // Target week already occupied by the source itself.
        var result = await Dup().Handle(new DuplicateSchedule.Command(source.Value.Id, NextMon), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Schedule.WeekAlreadyHasSchedule");
    }

    [Fact]
    public async Task Duplicate_UnknownSource_NotFound()
    {
        var result = await Dup().Handle(new DuplicateSchedule.Command(999999, WeekAfterNext), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Schedule.NotFound");
    }

    [Fact]
    public async Task Generate_CurrentWeek_Fails()
    {
        DateOnly thisMon = ScheduleWeek.MondayOf(DateOnly.FromDateTime(DateTime.UtcNow));
        var result = await Gen().Handle(new GenerateSchedule.Command(_templateId, thisMon), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Schedule.WeekNotFutureEnough");
    }

    [Fact]
    public async Task Generate_DuplicateWeek_Fails()
    {
        await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        var second = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Schedule.WeekAlreadyHasSchedule");
    }

    [Fact]
    public async Task GetSchedule_ReturnsHeaderAndAssignments()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        var handler = new GetSchedule.Handler(_ctx);
        var result = await handler.Handle(new GetSchedule.Query(created.Value.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Assignments.Should().NotBeEmpty();
        // Generated from a template → carries lineage.
        result.Value.GenerationType.Should().Be(ScheduleGenerationType.Manual);
        result.Value.SourceTemplateId.Should().Be(_templateId);
        string tplName = await _ctx.ScheduleTemplates.Where(t => t.Id == _templateId).Select(t => t.Name).FirstAsync();
        result.Value.SourceTemplateName.Should().Be(tplName);
    }

    [Fact]
    public async Task ListSchedules_ExcludesDeleted()
    {
        await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        var handler = new ListSchedules.Handler(_ctx);
        var result = await handler.Handle(new ListSchedules.Query(null, null), CancellationToken.None);
        result.IsSuccess.Should().BeTrue();
        result.Value.Should().OnlyContain(r =>
            r.GenerationType == ScheduleGenerationType.Manual && r.SourceTemplateId == _templateId);
    }

    [Fact]
    public async Task GetMySchedule_ReturnsOnlyOwnPublishedAssignments()
    {
        var now = DateTime.UtcNow;
        var published = new Schedule
        {
            WeekStartDate = NextMon, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment
                {
                    WorkDate = NextMon, ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = _cashierStaffId, CreatedAt = now, UpdatedAt = now
                }
            }
        };
        _ctx.Schedules.Add(published);
        await _ctx.SaveChangesAsync();

        var handler = new GetMySchedule.Handler(_ctx, StaffAs(_cashierStaffId), Clock(), ConfigPolicy());
        var result = await handler.Handle(new GetMySchedule.Query(null), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().NotBeEmpty();
        result.Value.Should().OnlyContain(a => a.StaffAccountId == _cashierStaffId);
        result.Value.Should().OnlyContain(a => a.RoleId == _cashierRoleId && a.RoleName != "");
        // NextMon is in the future → an upcoming status.
        result.Value.Should().OnlyContain(a => a.Status.StartsWith("UPCOMING"));
    }

    [Fact]
    public async Task GetMySchedule_WeekFilter_ReturnsAllDaysOfWeek()
    {
        var now = DateTime.UtcNow;
        var published = new Schedule
        {
            WeekStartDate = NextMon, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment
                {
                    WorkDate = NextMon, ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = _cashierStaffId, CreatedAt = now, UpdatedAt = now
                },
                new ScheduleAssignment
                {
                    WorkDate = NextMon.AddDays(3), ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = _cashierStaffId, CreatedAt = now, UpdatedAt = now
                }
            }
        };
        _ctx.Schedules.Add(published);
        await _ctx.SaveChangesAsync();

        var handler = new GetMySchedule.Handler(_ctx, StaffAs(_cashierStaffId), Clock(), ConfigPolicy());
        var result = await handler.Handle(new GetMySchedule.Query(NextMon), CancellationToken.None);

        // Week filter is on WeekStartDate, not WorkDate → both the Mon and Thu shifts come back.
        result.Value.Should().HaveCount(2);
        result.Value.Select(x => x.WorkDate).Should().BeEquivalentTo([NextMon, NextMon.AddDays(3)]);
    }

    [Theory]
    [InlineData(15, 0, GetMySchedule.Statuses.OffShift)]        // after 14:00 end
    [InlineData(10, 0, GetMySchedule.Statuses.InShift)]         // inside 06:00–14:00
    [InlineData(5, 0, GetMySchedule.Statuses.UpcomingLocked)]   // 1h before start (< 24h lead)
    public async Task GetMySchedule_ComputesStatusFromShiftTime(int hour, int minute, string expected)
    {
        var now = DateTime.UtcNow;
        var published = new Schedule
        {
            WeekStartDate = NextMon, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment
                {
                    WorkDate = NextMon, ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = _cashierStaffId, CreatedAt = now, UpdatedAt = now
                }
            }
        };
        _ctx.Schedules.Add(published);
        await _ctx.SaveChangesAsync();

        // Giờ trong InlineData là giờ treo tường Việt Nam — cùng hệ với Shift.BeginTime/EndTime.
        // Trước đây test dán thẳng nhãn Utc lên nó, khớp với handler khi handler cũng đọc giờ UTC.
        var at = VietnamTime.ToUtc(NextMon, new TimeOnly(hour, minute));
        var handler = new GetMySchedule.Handler(_ctx, StaffAs(_cashierStaffId), ClockAt(at), ConfigPolicy());
        var result = await handler.Handle(new GetMySchedule.Query(null), CancellationToken.None);

        result.Value.Should().ContainSingle().Which.Status.Should().Be(expected);
    }

    [Fact]
    public async Task GetMySchedule_PendingSwapBeatsSwappable()
    {
        var now = DateTime.UtcNow;
        var schedule = new Schedule
        {
            WeekStartDate = NextMon, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment
                {
                    WorkDate = NextMon, ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = _cashierStaffId, CreatedAt = now, UpdatedAt = now
                }
            }
        };
        _ctx.Schedules.Add(schedule);
        await _ctx.SaveChangesAsync();
        int assignId = schedule.Assignments.First().Id;

        _ctx.ShiftSwapRequests.Add(new ShiftSwapRequest
        {
            RequesterStaffAccountId = _cashierStaffId, RequesterAssignmentId = assignId, RequesterAssignmentVersion = 0,
            TargetStaffAccountId = _cookStaffId, TargetAssignmentId = assignId, TargetAssignmentVersion = 0,
            EarliestShiftStartAt = NextMon.ToDateTime(new TimeOnly(6, 0), DateTimeKind.Utc),
            Status = SwapStatus.Pending, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        // A week before the shift → would be swappable, but a pending swap wins.
        var at = NextMon.ToDateTime(new TimeOnly(6, 0), DateTimeKind.Utc).AddDays(-7);
        var handler = new GetMySchedule.Handler(_ctx, StaffAs(_cashierStaffId), ClockAt(at), ConfigPolicy());
        var result = await handler.Handle(new GetMySchedule.Query(null), CancellationToken.None);

        result.Value.Should().ContainSingle().Which.Status.Should().Be(GetMySchedule.Statuses.UpcomingPendingSwap);
    }

    // ---------- Batch edit (transactional all-or-nothing) ----------

    /// <summary>Draft schedule with two empty cashier slots (Mon + Wed); returns their assignment ids.</summary>
    private async Task<(int MonId, int WedId)> SeedTwoEmptyCashierSlotsAsync()
    {
        var now = DateTime.UtcNow;
        var schedule = new Schedule
        {
            WeekStartDate = NextMon, Status = ScheduleStatus.Draft, GenerationType = ScheduleGenerationType.Manual,
            CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment { WorkDate = NextMon, ShiftId = _shiftMorningId, RoleId = _cashierRoleId, StaffAccountId = null, CreatedAt = now, UpdatedAt = now },
                new ScheduleAssignment { WorkDate = NextMon.AddDays(2), ShiftId = _shiftMorningId, RoleId = _cashierRoleId, StaffAccountId = null, CreatedAt = now, UpdatedAt = now }
            }
        };
        _ctx.Schedules.Add(schedule);
        await _ctx.SaveChangesAsync();
        var slots = schedule.Assignments.OrderBy(a => a.WorkDate).ToList();
        return (slots[0].Id, slots[1].Id);
    }

    private EditScheduleAssignmentsBatch.Handler Batch() =>
        new(_ctx, StaffAs(_cashierStaffId), Clock(), Version(), ConfigPolicy());

    private EditScheduleAssignmentsBatch.Handler Batch(int maxHours) =>
        new(_ctx, StaffAs(_cashierStaffId), Clock(), Version(), ConfigPolicy(maxHours));

    [Fact]
    public async Task Batch_AppliesAllEdits()
    {
        var (monId, wedId) = await SeedTwoEmptyCashierSlotsAsync();
        int v = 0; // fresh draft assignments start at version 0

        var res = await Batch().Handle(new EditScheduleAssignmentsBatch.Command(
            await _ctx.Schedules.Where(s => s.Assignments.Any(a => a.Id == monId)).Select(s => s.Id).FirstAsync(),
            new[]
            {
                new EditScheduleAssignmentsBatch.Item(monId, _cashierStaffId, v),
                new EditScheduleAssignmentsBatch.Item(wedId, _cashierStaffId, v)
            }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Results.Should().HaveCount(2);
        (await _ctx.ScheduleAssignments.Where(a => a.Id == monId || a.Id == wedId)
            .AllAsync(a => a.StaffAccountId == _cashierStaffId)).Should().BeTrue();
    }

    [Fact]
    public async Task Batch_StaleVersionOnOne_RollsBackWhole()
    {
        var (monId, wedId) = await SeedTwoEmptyCashierSlotsAsync();
        int scheduleId = await _ctx.Schedules.Where(s => s.Assignments.Any(a => a.Id == monId)).Select(s => s.Id).FirstAsync();

        var res = await Batch().Handle(new EditScheduleAssignmentsBatch.Command(scheduleId, new[]
        {
            new EditScheduleAssignmentsBatch.Item(monId, _cashierStaffId, 0),
            new EditScheduleAssignmentsBatch.Item(wedId, _cashierStaffId, 999) // stale
        }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Schedule.ConcurrencyConflict");
        // Nothing persisted — Mon slot must still be empty in the DB (AsNoTracking bypasses the dirty tracked entity).
        (await _ctx.ScheduleAssignments.AsNoTracking().FirstAsync(a => a.Id == monId)).StaffAccountId.Should().BeNull();
    }

    [Fact]
    public async Task Batch_CumulativeWeeklyHoursWarning()
    {
        var (monId, wedId) = await SeedTwoEmptyCashierSlotsAsync();
        int scheduleId = await _ctx.Schedules.Where(s => s.Assignments.Any(a => a.Id == monId)).Select(s => s.Id).FirstAsync();

        // Two 8h morning shifts to the same staff = 16h > 10h cap → both flagged (only visible when the
        // batch is evaluated together; single-slot would see 8h each and not warn).
        var res = await Batch(maxHours: 10).Handle(new EditScheduleAssignmentsBatch.Command(scheduleId, new[]
        {
            new EditScheduleAssignmentsBatch.Item(monId, _cashierStaffId, 0),
            new EditScheduleAssignmentsBatch.Item(wedId, _cashierStaffId, 0)
        }), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Results.Should().OnlyContain(r => r.Warnings.Any(w => w.Code == "MAX_HOURS_PER_WEEK"));
    }

    [Fact]
    public async Task Batch_AssignmentNotInSchedule_Fails()
    {
        var (monId, _) = await SeedTwoEmptyCashierSlotsAsync();
        int scheduleId = await _ctx.Schedules.Where(s => s.Assignments.Any(a => a.Id == monId)).Select(s => s.Id).FirstAsync();

        var res = await Batch().Handle(new EditScheduleAssignmentsBatch.Command(scheduleId, new[]
        {
            new EditScheduleAssignmentsBatch.Item(monId, _cashierStaffId, 0),
            new EditScheduleAssignmentsBatch.Item(999999, _cashierStaffId, 0)
        }), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Schedule.AssignmentNotFound");
    }

    // ---------- Preview assignment (dry-run warnings) ----------

    /// <summary>Draft with a Mon slot already worked by cashier + an empty Wed slot to preview onto.</summary>
    private async Task<(int TargetAssignmentId, int MonAssignmentId)> SeedPreviewScheduleAsync()
    {
        var now = DateTime.UtcNow;
        var schedule = new Schedule
        {
            WeekStartDate = NextMon, Status = ScheduleStatus.Draft, GenerationType = ScheduleGenerationType.Manual,
            CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment
                {
                    WorkDate = NextMon, ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = _cashierStaffId, CreatedAt = now, UpdatedAt = now
                },
                new ScheduleAssignment
                {
                    WorkDate = NextMon.AddDays(2), ShiftId = _shiftMorningId, RoleId = _cashierRoleId,
                    StaffAccountId = null, CreatedAt = now, UpdatedAt = now
                }
            }
        };
        _ctx.Schedules.Add(schedule);
        await _ctx.SaveChangesAsync();
        var slots = schedule.Assignments.OrderBy(x => x.WorkDate).ToList();
        return (slots[1].Id, slots[0].Id);
    }

    [Fact]
    public async Task Preview_WarnsWhenExceedingWeeklyHours()
    {
        var (targetId, _) = await SeedPreviewScheduleAsync(); // cashier already works 8h Mon; target is 8h Wed

        var handler = new PreviewScheduleAssignment.Handler(_ctx, ConfigPolicy(maxHoursPerWeek: 10));
        var result = await handler.Handle(
            new PreviewScheduleAssignment.Query(targetId, _cashierStaffId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.HasWarnings.Should().BeTrue();
        result.Value.Warnings.Should().Contain(w => w.Code == "MAX_HOURS_PER_WEEK" && w.Severity == "WARNING");
    }

    [Fact]
    public async Task Preview_NoWarningsForValidFit()
    {
        var (targetId, _) = await SeedPreviewScheduleAsync(); // 8h + 8h = 16h ≤ 48h default

        var handler = new PreviewScheduleAssignment.Handler(_ctx, ConfigPolicy());
        var result = await handler.Handle(
            new PreviewScheduleAssignment.Query(targetId, _cashierStaffId), CancellationToken.None);

        result.Value.HasWarnings.Should().BeFalse();
        result.Value.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_RoleMismatchIsFlagged()
    {
        var (targetId, _) = await SeedPreviewScheduleAsync(); // slot needs cashier role

        var handler = new PreviewScheduleAssignment.Handler(_ctx, ConfigPolicy());
        var result = await handler.Handle(
            new PreviewScheduleAssignment.Query(targetId, _cookStaffId), CancellationToken.None); // cook ≠ cashier

        result.Value.Warnings.Should().Contain(w => w.Code == "ROLE_MISMATCH" && w.Severity == "ERROR");
    }

    [Fact]
    public async Task Preview_ClearingSlotHasNoWarnings()
    {
        var (targetId, _) = await SeedPreviewScheduleAsync();

        var handler = new PreviewScheduleAssignment.Handler(_ctx, ConfigPolicy());
        var result = await handler.Handle(
            new PreviewScheduleAssignment.Query(targetId, null), CancellationToken.None);

        result.Value.HasWarnings.Should().BeFalse();
    }

    [Fact]
    public async Task Publish_DraftBecomesPublished()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        var handler = new PublishSchedule.Handler(_ctx, Staff(), Clock(), Version());
        var result = await handler.Handle(new PublishSchedule.Command(created.Value.Id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _ctx.Schedules.FirstAsync(s => s.Id == created.Value.Id)).Status.Should().Be("PUBLISHED");
    }

    [Fact]
    public async Task Publish_AlreadyPublished_Fails()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        var handler = new PublishSchedule.Handler(_ctx, Staff(), Clock(), Version());
        await handler.Handle(new PublishSchedule.Command(created.Value.Id), CancellationToken.None);
        var second = await handler.Handle(new PublishSchedule.Command(created.Value.Id), CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Schedule.NotDraft");
    }

    [Fact]
    public async Task Scrap_DraftBecomesDeleted_AndWeekFreesUp()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);

        var scrap = new ScrapSchedule.Handler(_ctx, Staff(), Clock(), Version());
        var scrapped = await scrap.Handle(new ScrapSchedule.Command(created.Value.Id), CancellationToken.None);
        scrapped.IsSuccess.Should().BeTrue();

        // Week is free again → can regenerate.
        var regen = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        regen.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Scrap_Published_Fails()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        await new PublishSchedule.Handler(_ctx, Staff(), Clock(), Version())
            .Handle(new PublishSchedule.Command(created.Value.Id), CancellationToken.None);

        var scrap = new ScrapSchedule.Handler(_ctx, Staff(), Clock(), Version());
        var result = await scrap.Handle(new ScrapSchedule.Command(created.Value.Id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Schedule.NotDraft");
    }

    [Fact]
    public async Task Edit_FillsSlot_AndReturnsRoleMismatchWarning()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        var slot = await _ctx.ScheduleAssignments.FirstAsync(a => a.ScheduleId == created.Value.Id);

        // Assign a KITCHEN staff into a CASHIER slot → allowed but warned.
        var handler = new EditScheduleAssignment.Handler(_ctx, Staff(), Clock(), Version(), ConfigPolicy());
        var result = await handler.Handle(new EditScheduleAssignment.Command(
            slot.Id, _cookStaffId, slot.Version), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Warnings.Should().Contain(w => w.Code == "ROLE_MISMATCH" && w.Severity == "ERROR");
        (await _ctx.ScheduleAssignments.FirstAsync(a => a.Id == slot.Id)).StaffAccountId.Should().Be(_cookStaffId);
    }

    [Fact]
    public async Task Edit_StaleVersion_Conflict()
    {
        var created = await Gen().Handle(new GenerateSchedule.Command(_templateId, NextMon), CancellationToken.None);
        var slot = await _ctx.ScheduleAssignments.FirstAsync(a => a.ScheduleId == created.Value.Id);
        int staleVersion = slot.Version;

        var handler = new EditScheduleAssignment.Handler(_ctx, Staff(), Clock(), Version(), ConfigPolicy());
        await handler.Handle(new EditScheduleAssignment.Command(slot.Id, _cashierStaffId, staleVersion), CancellationToken.None);

        // Second edit with the now-stale version.
        var stale = await handler.Handle(new EditScheduleAssignment.Command(slot.Id, null, staleVersion), CancellationToken.None);
        stale.IsFailure.Should().BeTrue();
        stale.Error.Code.Should().Be("Schedule.ConcurrencyConflict");
    }
}
