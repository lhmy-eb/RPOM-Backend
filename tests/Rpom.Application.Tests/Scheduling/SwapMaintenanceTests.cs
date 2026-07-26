using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Configuration;
using Rpom.Application.SwapRequests.RunSwapMaintenance;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Scheduling;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Scheduling;

public sealed class SwapMaintenanceTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private int _staffA, _staffB;
    private int _assignA, _assignB;

    private static readonly DateTime Now = new(2026, 7, 20, 9, 0, 0, DateTimeKind.Utc);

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
        var cashierRole = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var mgrRole = new Role { Code = "MANAGER", Name = "Manager", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a = new StaffAccount { Username = "a", PasswordHash = "x", FullName = "A", Email = "a@x.com", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var b = new StaffAccount { Username = "b", PasswordHash = "x", FullName = "B", Email = "b@x.com", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var mgr = new StaffAccount { Username = "m", PasswordHash = "x", FullName = "M", Email = "m@x.com", Role = mgrRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S", Name = "Ca", BeginTime = new TimeOnly(6, 0), EndTime = new TimeOnly(14, 0), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(cashierRole, mgrRole, a, b, mgr, shift);
        await _ctx.SaveChangesAsync();
        _staffA = a.Id; _staffB = b.Id;

        var week = new DateOnly(2026, 7, 27);
        var schedule = new Schedule
        {
            WeekStartDate = week, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment { WorkDate = week, ShiftId = shift.Id, RoleId = cashierRole.Id, StaffAccountId = a.Id, CreatedAt = now, UpdatedAt = now },
                new ScheduleAssignment { WorkDate = week.AddDays(1), ShiftId = shift.Id, RoleId = cashierRole.Id, StaffAccountId = b.Id, CreatedAt = now, UpdatedAt = now }
            }
        };
        _ctx.Schedules.Add(schedule);
        await _ctx.SaveChangesAsync();

        var slots = await _ctx.ScheduleAssignments.OrderBy(x => x.WorkDate).ToListAsync();
        _assignA = slots[0].Id; _assignB = slots[1].Id;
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

    private static IConfigValueService Config(int escalationHours = 24)
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.ScheduleSwapEscalationLeadTimeHours, Arg.Any<CancellationToken>())
            .Returns(escalationHours.ToString());
        return c;
    }

    private async Task<int> SeedPendingAsync(DateTime earliestStart, DateTime? escalationSentAt = null)
    {
        var now = DateTime.UtcNow;
        var swap = new ShiftSwapRequest
        {
            RequesterStaffAccountId = _staffA, RequesterAssignmentId = _assignA, RequesterAssignmentVersion = 0,
            TargetStaffAccountId = _staffB, TargetAssignmentId = _assignB, TargetAssignmentVersion = 0,
            EarliestShiftStartAt = earliestStart, Status = SwapStatus.Pending,
            EscalationEmailSentAt = escalationSentAt, CreatedAt = now, UpdatedAt = now
        };
        _ctx.ShiftSwapRequests.Add(swap);
        await _ctx.SaveChangesAsync();
        return swap.Id;
    }

    private (RunSwapMaintenance.Handler Handler, List<EmailMessage> Sent) Maintenance(DateTime at, int escalationHours = 24)
    {
        var sender = Substitute.For<IEmailSender>();
        List<EmailMessage> captured = [];
        sender.SendManyAsync(Arg.Do<IEnumerable<EmailMessage>>(m => captured.AddRange(m)), Arg.Any<CancellationToken>());
        return (new RunSwapMaintenance.Handler(_ctx, ClockAt(at), Config(escalationHours), sender), captured);
    }

    [Fact]
    public async Task Escalate_WithinWindow_SendsOnceAndStampsSentAt()
    {
        // Shift starts in 12h; escalation window is 24h → inside the window.
        int id = await SeedPendingAsync(Now.AddHours(12));

        var (handler, sent) = Maintenance(Now);
        var result = await handler.Handle(new RunSwapMaintenance.Command(), CancellationToken.None);

        result.Value.Escalated.Should().Be(1);
        sent.Select(m => m.ToAddress).Should().BeEquivalentTo(["a@x.com", "b@x.com", "m@x.com"]);
        (await _ctx.ShiftSwapRequests.FirstAsync(r => r.Id == id)).EscalationEmailSentAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Escalate_SecondRun_DoesNotResend()
    {
        await SeedPendingAsync(Now.AddHours(12));

        var (first, _) = Maintenance(Now);
        await first.Handle(new RunSwapMaintenance.Command(), CancellationToken.None);

        var (second, sentAgain) = Maintenance(Now);
        var result = await second.Handle(new RunSwapMaintenance.Command(), CancellationToken.None);

        result.Value.Escalated.Should().Be(0);
        sentAgain.Should().BeEmpty();
    }

    [Fact]
    public async Task Escalate_OutsideWindow_DoesNothing()
    {
        // Shift starts in 72h; window 24h → not yet.
        await SeedPendingAsync(Now.AddHours(72));

        var (handler, sent) = Maintenance(Now);
        var result = await handler.Handle(new RunSwapMaintenance.Command(), CancellationToken.None);

        result.Value.Escalated.Should().Be(0);
        sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Expire_WhenEarliestShiftPassed_SetsExpired()
    {
        int id = await SeedPendingAsync(Now.AddHours(-1));

        var (handler, _) = Maintenance(Now);
        var result = await handler.Handle(new RunSwapMaintenance.Command(), CancellationToken.None);

        result.Value.Expired.Should().Be(1);
        (await _ctx.ShiftSwapRequests.FirstAsync(r => r.Id == id)).Status.Should().Be("EXPIRED");
    }

    [Fact]
    public async Task Expire_LeavesFutureRequestsPending()
    {
        int id = await SeedPendingAsync(Now.AddHours(72));

        var (handler, _) = Maintenance(Now);
        var result = await handler.Handle(new RunSwapMaintenance.Command(), CancellationToken.None);

        result.Value.Expired.Should().Be(0);
        (await _ctx.ShiftSwapRequests.FirstAsync(r => r.Id == id)).Status.Should().Be("PENDING");
    }
}
