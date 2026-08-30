using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Email;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Scheduling.EventHandlers;
using Rpom.Application.SwapRequests.ApproveSwapRequest;
using Rpom.Application.SwapRequests.CancelSwapRequest;
using Rpom.Application.SwapRequests.CreateSwapRequest;
using Rpom.Application.SwapRequests.ExpireSwapsOnWorkDate;
using Rpom.Application.SwapRequests.ListMySwapRequests;
using Rpom.Application.SwapRequests.ListSwapCandidates;
using Rpom.Application.SwapRequests.ListSwapRequests;
using Rpom.Application.SwapRequests.RejectSwapRequest;
using Rpom.Application.Common;
using Rpom.Domain.Access;
using Rpom.Domain.Operations;
using Rpom.Domain.Scheduling;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Scheduling;

public sealed class SwapRequestHandlerTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private int _staffA, _staffB, _manager, _cookStaff;
    private int _assignA, _assignB, _assignCook;

    // "now" is fixed well before the shifts so the lead-time gate passes by default.
    private static readonly DateTime Now = new(2026, 7, 20, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Week = new(2026, 7, 27);         // shifts are a week out
    private static readonly TimeOnly ShiftStart = new(6, 0);

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(_db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new ConcurrencyVersionInterceptor())
            .Options;
        _ctx = new ApplicationDbContext(options);
        await _ctx.Database.MigrateAsync();

        var now = DateTime.UtcNow;
        var cashierRole = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var cookRole = new Role { Code = "KITCHEN_STAFF", Name = "Kitchen", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var mgrRole = new Role { Code = "MANAGER", Name = "Manager", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a = new StaffAccount { Username = "a", PasswordHash = "x", FullName = "Nhân viên A", Email = "a@x.com", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var b = new StaffAccount { Username = "b", PasswordHash = "x", FullName = "Nhân viên B", Email = "b@x.com", Role = cashierRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var cook = new StaffAccount { Username = "k", PasswordHash = "x", FullName = "Bếp", Email = "k@x.com", Role = cookRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var mgr = new StaffAccount { Username = "m", PasswordHash = "x", FullName = "Quản lý", Email = "m@x.com", Role = mgrRole, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S", Name = "Ca sáng", BeginTime = ShiftStart, EndTime = new TimeOnly(14, 0), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(cashierRole, cookRole, mgrRole, a, b, cook, mgr, shift);
        await _ctx.SaveChangesAsync();
        _staffA = a.Id; _staffB = b.Id; _cookStaff = cook.Id; _manager = mgr.Id;

        // Published schedule: A on Mon, B on Tue (same cashier role), cook on Wed (different role).
        var schedule = new Schedule
        {
            WeekStartDate = Week, Status = ScheduleStatus.Published, GenerationType = ScheduleGenerationType.Manual,
            PublishedAt = now, CreatedAt = now, UpdatedAt = now,
            Assignments =
            {
                new ScheduleAssignment { WorkDate = Week, ShiftId = shift.Id, RoleId = cashierRole.Id, StaffAccountId = a.Id, CreatedAt = now, UpdatedAt = now },
                new ScheduleAssignment { WorkDate = Week.AddDays(1), ShiftId = shift.Id, RoleId = cashierRole.Id, StaffAccountId = b.Id, CreatedAt = now, UpdatedAt = now },
                new ScheduleAssignment { WorkDate = Week.AddDays(2), ShiftId = shift.Id, RoleId = cookRole.Id, StaffAccountId = cook.Id, CreatedAt = now, UpdatedAt = now }
            }
        };
        _ctx.Schedules.Add(schedule);
        await _ctx.SaveChangesAsync();

        var slots = await _ctx.ScheduleAssignments.OrderBy(x => x.WorkDate).ToListAsync();
        _assignA = slots[0].Id; _assignB = slots[1].Id; _assignCook = slots[2].Id;
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    private static ICurrentStaff StaffAs(int id)
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(id);
        return s;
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

    private static IConfigValueService Config(int leadHours = 24)
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.ScheduleSwapRequestLeadTimeHours, Arg.Any<CancellationToken>())
            .Returns(leadHours.ToString());
        return c;
    }

    private CreateSwapRequest.Handler Create(int actor, DateTime? at = null, int leadHours = 24) =>
        new(_ctx, StaffAs(actor), ClockAt(at ?? Now), Version(), Config(leadHours));

    private async Task<int> CreatePendingAsync()
    {
        var r = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);
        r.IsSuccess.Should().BeTrue();
        return r.Value.Id;
    }

    // ---------- Create ----------

    [Fact]
    public async Task Create_Valid_CreatesPendingWithEarliestStart()
    {
        var result = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("PENDING");
        // Earliest of Mon 06:00 and Tue 06:00 → Monday's shift start.
        // ShiftStart là giờ Việt Nam (giống Shift.BeginTime), nên mốc UTC phải quy đổi.
        result.Value.EarliestShiftStartAt.Should().Be(VietnamTime.ToUtc(Week, ShiftStart));

        var swap = await _ctx.ShiftSwapRequests.SingleAsync();
        swap.RequesterStaffAccountId.Should().Be(_staffA);
        swap.TargetStaffAccountId.Should().Be(_staffB);
    }

    [Fact]
    public async Task Create_TargetDifferentRole_Fails()
    {
        var result = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignCook), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.RoleMismatch");
    }

    [Fact]
    public async Task Create_NotOwnAssignment_Fails()
    {
        // B tries to offer A's slot.
        var result = await Create(_staffB).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.NotOwnAssignment");
    }

    [Fact]
    public async Task Create_TargetIsSelf_Fails()
    {
        var result = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignA), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.SameStaff");
    }

    [Fact]
    public async Task Create_TooCloseToShift_Fails()
    {
        // 1h before the Monday shift, lead time 24h → too late.
        DateTime justBefore = Week.ToDateTime(ShiftStart, DateTimeKind.Utc).AddHours(-1);
        var result = await Create(_staffA, justBefore).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.LeadTimeTooLate");
    }

    [Fact]
    public async Task Create_DuplicatePending_Fails()
    {
        await CreatePendingAsync();
        var second = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Swap.AlreadyPending");
    }

    [Fact]
    public async Task Create_RequesterAlreadyHasOverlappingShift_Fails()
    {
        // A already works Tue 06:00-14:00 under a different role — the exact same day+time as B's slot
        // (the slot A would move INTO). Approving the swap would double-book A that hour.
        var mgrRole = await _ctx.Roles.FirstAsync(r => r.Code == "MANAGER");
        var shift = await _ctx.Shifts.FirstAsync();
        var schedule = await _ctx.Schedules.FirstAsync();
        DateTime now = DateTime.UtcNow;
        _ctx.ScheduleAssignments.Add(new ScheduleAssignment
        {
            ScheduleId = schedule.Id, WorkDate = Week.AddDays(1), ShiftId = shift.Id, RoleId = mgrRole.Id,
            StaffAccountId = _staffA, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        var result = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.RequesterScheduleConflict");
    }

    [Fact]
    public async Task Create_TargetAlreadyHasOverlappingShift_Fails()
    {
        // B already works Mon 06:00-14:00 under a different role — the exact same day+time as A's slot
        // (the slot B would move INTO). Approving the swap would double-book B that hour.
        var mgrRole = await _ctx.Roles.FirstAsync(r => r.Code == "MANAGER");
        var shift = await _ctx.Shifts.FirstAsync();
        var schedule = await _ctx.Schedules.FirstAsync();
        DateTime now = DateTime.UtcNow;
        _ctx.ScheduleAssignments.Add(new ScheduleAssignment
        {
            ScheduleId = schedule.Id, WorkDate = Week, ShiftId = shift.Id, RoleId = mgrRole.Id,
            StaffAccountId = _staffB, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        var result = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.TargetScheduleConflict");
    }

    [Fact]
    public async Task Create_RequesterHasAdjacentNonOverlappingShift_Succeeds()
    {
        // A also works Tue 15:00-23:00 — starts right after B's slot ends (14:00), so there's no real
        // time clash (only the advisory MIN_REST policy would fire) — must NOT block creation.
        var eveningShift = new Shift
        {
            Code = "S2", Name = "Ca chiều", BeginTime = new TimeOnly(15, 0), EndTime = new TimeOnly(23, 0),
            IsActive = true, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        };
        _ctx.Shifts.Add(eveningShift);
        await _ctx.SaveChangesAsync();

        var mgrRole = await _ctx.Roles.FirstAsync(r => r.Code == "MANAGER");
        var schedule = await _ctx.Schedules.FirstAsync();
        DateTime now = DateTime.UtcNow;
        _ctx.ScheduleAssignments.Add(new ScheduleAssignment
        {
            ScheduleId = schedule.Id, WorkDate = Week.AddDays(1), ShiftId = eveningShift.Id, RoleId = mgrRole.Id,
            StaffAccountId = _staffA, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        var result = await Create(_staffA).Handle(
            new CreateSwapRequest.Command(_assignA, _assignB), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    // ---------- Cancel ----------

    [Fact]
    public async Task Cancel_ByRequester_Cancels()
    {
        int id = await CreatePendingAsync();

        var result = await new CancelSwapRequest.Handler(_ctx, StaffAs(_staffA), ClockAt(Now), Version())
            .Handle(new CancelSwapRequest.Command(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _ctx.ShiftSwapRequests.SingleAsync()).Status.Should().Be("CANCELLED");
    }

    [Fact]
    public async Task Cancel_ByOtherStaff_Fails()
    {
        int id = await CreatePendingAsync();

        var result = await new CancelSwapRequest.Handler(_ctx, StaffAs(_staffB), ClockAt(Now), Version())
            .Handle(new CancelSwapRequest.Command(id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.NotRequester");
    }

    [Fact]
    public async Task Cancel_NonPending_Fails()
    {
        int id = await CreatePendingAsync();
        var cancel = new CancelSwapRequest.Handler(_ctx, StaffAs(_staffA), ClockAt(Now), Version());
        await cancel.Handle(new CancelSwapRequest.Command(id), CancellationToken.None);

        var second = await cancel.Handle(new CancelSwapRequest.Command(id), CancellationToken.None);
        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("Swap.NotPending");
    }

    // ---------- Approve / Reject ----------

    [Fact]
    public async Task Approve_SwapsBothAssignments()
    {
        int id = await CreatePendingAsync();

        var result = await new ApproveSwapRequest.Handler(_ctx, StaffAs(_manager), ClockAt(Now), Version())
            .Handle(new ApproveSwapRequest.Command(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _ctx.ShiftSwapRequests.SingleAsync()).Status.Should().Be("APPROVED");
        (await _ctx.ScheduleAssignments.FirstAsync(x => x.Id == _assignA)).StaffAccountId.Should().Be(_staffB);
        (await _ctx.ScheduleAssignments.FirstAsync(x => x.Id == _assignB)).StaffAccountId.Should().Be(_staffA);
    }

    [Fact]
    public async Task Approve_AssignmentChangedSinceRequest_Fails()
    {
        int id = await CreatePendingAsync();

        // Someone edits one of the assignments while the request sits pending → Version bumps.
        var slot = await _ctx.ScheduleAssignments.FirstAsync(x => x.Id == _assignB);
        slot.StaffAccountId = _staffB;
        slot.UpdatedAt = DateTime.UtcNow;
        _ctx.Entry(slot).Property(x => x.UpdatedAt).IsModified = true;
        await _ctx.SaveChangesAsync();

        var result = await new ApproveSwapRequest.Handler(_ctx, StaffAs(_manager), ClockAt(Now), Version())
            .Handle(new ApproveSwapRequest.Command(id), CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("Swap.AssignmentChanged");
    }

    [Fact]
    public async Task Reject_SetsStatusAndNote()
    {
        int id = await CreatePendingAsync();

        var result = await new RejectSwapRequest.Handler(_ctx, StaffAs(_manager), ClockAt(Now), Version())
            .Handle(new RejectSwapRequest.Command(id, "Thiếu người ca đó"), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var swap = await _ctx.ShiftSwapRequests.SingleAsync();
        swap.Status.Should().Be("REJECTED");
        swap.ReviewNote.Should().Be("Thiếu người ca đó");
        // Assignments untouched.
        (await _ctx.ScheduleAssignments.FirstAsync(x => x.Id == _assignA)).StaffAccountId.Should().Be(_staffA);
    }

    // ---------- List ----------

    [Fact]
    public async Task List_Manager_SeesAll_Staff_SeesOwn()
    {
        await CreatePendingAsync();

        var all = await new ListSwapRequests.Handler(_ctx, StaffAs(_manager))
            .Handle(new ListSwapRequests.Query(null, Mine: false), CancellationToken.None);
        all.Value.Should().ContainSingle();
        all.Value[0].RequesterName.Should().Be("Nhân viên A");

        var mineCook = await new ListSwapRequests.Handler(_ctx, StaffAs(_cookStaff))
            .Handle(new ListSwapRequests.Query(null, Mine: true), CancellationToken.None);
        mineCook.Value.Should().BeEmpty(); // cook is neither requester nor target

        var mineB = await new ListSwapRequests.Handler(_ctx, StaffAs(_staffB))
            .Handle(new ListSwapRequests.Query(null, Mine: true), CancellationToken.None);
        mineB.Value.Should().ContainSingle(); // B is the target
    }

    [Fact]
    public async Task ListMine_SplitsCreatedAndIncoming()
    {
        await CreatePendingAsync(); // requester = A, target = B

        var forA = await new ListMySwapRequests.Handler(_ctx, StaffAs(_staffA))
            .Handle(new ListMySwapRequests.Query(null), CancellationToken.None);
        forA.Value.Created.Should().ContainSingle(x => x.RequesterStaffAccountId == _staffA);
        forA.Value.Incoming.Should().BeEmpty();

        var forB = await new ListMySwapRequests.Handler(_ctx, StaffAs(_staffB))
            .Handle(new ListMySwapRequests.Query(null), CancellationToken.None);
        forB.Value.Created.Should().BeEmpty();
        forB.Value.Incoming.Should().ContainSingle(x => x.TargetStaffAccountId == _staffB);
    }

    [Fact]
    public async Task Candidates_SameRoleOtherStaff_ExcludesSelfDifferentRoleAndPending()
    {
        var handler = new ListSwapCandidates.Handler(_ctx, StaffAs(_staffA), ClockAt(Now), Config());

        var before = await handler.Handle(new ListSwapCandidates.Query(_assignA), CancellationToken.None);
        before.IsSuccess.Should().BeTrue();
        // Only B's cashier shift qualifies: not self (A), not the cook (different role).
        before.Value.Should().ContainSingle(x => x.AssignmentId == _assignB && x.StaffName == "Nhân viên B");

        // Once A↔B is pending, both are locked → no candidates left for A.
        await CreatePendingAsync();
        var after = await handler.Handle(new ListSwapCandidates.Query(_assignA), CancellationToken.None);
        after.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task Candidates_ExcludesWhenRequesterAlreadyOverlapsCandidateSlot()
    {
        // A already works Tue 06:00-14:00 (B's slot) under a different role — swapping in would
        // double-book A, so B must not appear as a candidate.
        var mgrRole = await _ctx.Roles.FirstAsync(r => r.Code == "MANAGER");
        var shift = await _ctx.Shifts.FirstAsync();
        var schedule = await _ctx.Schedules.FirstAsync();
        DateTime now = DateTime.UtcNow;
        _ctx.ScheduleAssignments.Add(new ScheduleAssignment
        {
            ScheduleId = schedule.Id, WorkDate = Week.AddDays(1), ShiftId = shift.Id, RoleId = mgrRole.Id,
            StaffAccountId = _staffA, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        var result = await new ListSwapCandidates.Handler(_ctx, StaffAs(_staffA), ClockAt(Now), Config())
            .Handle(new ListSwapCandidates.Query(_assignA), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task Candidates_ExcludesWhenCandidateStaffAlreadyOverlapsRequesterSlot()
    {
        // B already works Mon 06:00-14:00 (A's slot) under a different role — swapping in would
        // double-book B, so B must not appear as a candidate.
        var mgrRole = await _ctx.Roles.FirstAsync(r => r.Code == "MANAGER");
        var shift = await _ctx.Shifts.FirstAsync();
        var schedule = await _ctx.Schedules.FirstAsync();
        DateTime now = DateTime.UtcNow;
        _ctx.ScheduleAssignments.Add(new ScheduleAssignment
        {
            ScheduleId = schedule.Id, WorkDate = Week, ShiftId = shift.Id, RoleId = mgrRole.Id,
            StaffAccountId = _staffB, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();

        var result = await new ListSwapCandidates.Handler(_ctx, StaffAs(_staffA), ClockAt(Now), Config())
            .Handle(new ListSwapCandidates.Query(_assignA), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task Candidates_RejectsNotOwnAssignment()
    {
        var result = await new ListSwapCandidates.Handler(_ctx, StaffAs(_staffA), ClockAt(Now), Config())
            .Handle(new ListSwapCandidates.Query(_assignB), CancellationToken.None); // B's slot, not A's
        result.IsFailure.Should().BeTrue();
        result.Error.Should().Be(ShiftSwapRequestErrors.NotOwnAssignment);
    }

    // ---------- Work-date expiry ----------

    [Fact]
    public async Task ExpireOnWorkDate_ExpiresPendingWhoseAssignmentIsToday()
    {
        await CreatePendingAsync(); // A(Mon Week) ↔ B(Tue Week+1), pending

        // Days before either work date → nothing expires.
        var early = await new ExpireSwapsOnWorkDate.Handler(_ctx, ClockAt(Now))
            .Handle(new ExpireSwapsOnWorkDate.Command(), CancellationToken.None);
        early.Value.Expired.Should().Be(0);
        (await _ctx.ShiftSwapRequests.SingleAsync()).Status.Should().Be(SwapStatus.Pending);

        // On the requester's work day (Week) → expired even though its shift (06:00) hasn't started yet.
        var onDay = await new ExpireSwapsOnWorkDate.Handler(
                _ctx, ClockAt(Week.ToDateTime(new TimeOnly(0, 0), DateTimeKind.Utc)))
            .Handle(new ExpireSwapsOnWorkDate.Command(), CancellationToken.None);
        onDay.Value.Expired.Should().Be(1);
        (await _ctx.ShiftSwapRequests.SingleAsync()).Status.Should().Be(SwapStatus.Expired);
    }

    // ---------- Email handlers ----------

    [Fact]
    public async Task CreatedEmailHandler_EmailsManagerAndBothStaff()
    {
        int id = await CreatePendingAsync();

        var sender = Substitute.For<IEmailSender>();
        List<EmailMessage> captured = [];
        sender.SendManyAsync(Arg.Do<IEnumerable<EmailMessage>>(m => captured = m.ToList()), Arg.Any<CancellationToken>());

        await new SwapRequestCreatedEmailHandler(_ctx, sender)
            .Handle(new SwapRequestCreatedDomainEvent(id), CancellationToken.None);

        // Requester (A) + target (B) + manager (M).
        captured.Select(m => m.ToAddress).Should().BeEquivalentTo(["a@x.com", "b@x.com", "m@x.com"]);
    }

    [Fact]
    public async Task ReviewedEmailHandler_EmailsBothStaff()
    {
        int id = await CreatePendingAsync();

        var sender = Substitute.For<IEmailSender>();
        List<EmailMessage> captured = [];
        sender.SendManyAsync(Arg.Do<IEnumerable<EmailMessage>>(m => captured = m.ToList()), Arg.Any<CancellationToken>());

        await new SwapReviewedEmailHandler(_ctx, sender)
            .Handle(new SwapReviewedDomainEvent(id, true), CancellationToken.None);

        captured.Select(m => m.ToAddress).Should().BeEquivalentTo(["a@x.com", "b@x.com"]);
    }
}
