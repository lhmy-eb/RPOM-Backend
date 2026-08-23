using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Behaviors;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Messaging;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.AcquireTableLock;
using Rpom.Application.Cashier.ReleaseTableLock;
using Rpom.Domain.Access;
using Rpom.Domain.Common;
using Rpom.Domain.Restaurant;
using Rpom.Domain.Operations;
using Rpom.Domain.Sales;
using Rpom.Domain.Sales.CashDrawer;
using Rpom.Infrastructure.Database;
using Rpom.Infrastructure.Tables;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Cashier;

/// <summary>Integration coverage for the W0 table operation lock (acquire/release/guard).</summary>
public sealed class TableLockTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;
    private DbContextOptions<ApplicationDbContext> _options = null!;
    private int _staffA;
    private int _staffB;
    private int _tableId;
    private int _secondaryTableId;

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _db.GetConnectionString(),
                o => o.MigrationsHistoryTable(HistoryRepository.DefaultTableName, Schemas.Default).UseVector())
            .UseSnakeCaseNamingConvention()
            .Options;
        _ctx = new ApplicationDbContext(_options);
        await _ctx.Database.MigrateAsync();
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task Acquire_OnFreeTable_Succeeds_AndBumpsFloorPlan()
    {
        var version = Substitute.For<IVersionService>();
        var r = await Acquire(_staffA, version);

        r.IsSuccess.Should().BeTrue();
        r.Value.StaffAccountId.Should().Be(_staffA);
        await version.Received(1).BumpAsync(VersionScopes.FloorPlan, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Acquire_ReturnsEffectiveConfiguredTtl()
    {
        var result = await Acquire(_staffA, configuredTtlSeconds: 15);

        result.IsSuccess.Should().BeTrue();
        result.Value.TtlSeconds.Should().Be(15);
        (result.Value.ExpiresAt - result.Value.AcquiredAt).TotalSeconds.Should().Be(15);
    }

    [Fact]
    public async Task Acquire_Mine_IsHeartbeat_NoBump()
    {
        await Acquire(_staffA);
        var version = Substitute.For<IVersionService>();
        var r = await Acquire(_staffA, version);

        r.IsSuccess.Should().BeTrue();
        await version.DidNotReceive().BumpAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Acquire_HeldByOther_Live_Blocked()
    {
        await Acquire(_staffA);
        var r = await Acquire(_staffB);

        r.IsFailure.Should().BeTrue();
        r.Error.Code.Should().Be("TableLock.HeldByOther");
    }

    [Fact]
    public async Task Acquire_HeldByOther_Stale_TakenOver()
    {
        await Acquire(_staffA);
        // Age staff A's lock beyond TTL.
        var row = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        row.LastHeartbeatAt = DateTime.UtcNow.AddSeconds(-(ITableOperationGuard.DefaultTtlSeconds + 5));
        await _ctx.SaveChangesAsync();

        var r = await Acquire(_staffB);
        r.IsSuccess.Should().BeTrue();
        r.Value.StaffAccountId.Should().Be(_staffB);
    }

    [Fact]
    public async Task Release_Mine_RemovesLock()
    {
        await Acquire(_staffA);
        var rel = new ReleaseTableLock.Handler(_ctx, Staff(_staffA), Substitute.For<IVersionService>(),
            ModeService(TicketTableMode.QuickService));
        var r = await rel.Handle(new ReleaseTableLock.Command(_tableId), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        (await _ctx.TableLocks.AnyAsync(l => l.TableId == _tableId)).Should().BeFalse();
    }

    [Fact]
    public async Task Release_NotMine_NoOp()
    {
        await Acquire(_staffA);
        var rel = new ReleaseTableLock.Handler(_ctx, Staff(_staffB), Substitute.For<IVersionService>(),
            ModeService(TicketTableMode.QuickService));
        var r = await rel.Handle(new ReleaseTableLock.Command(_tableId), CancellationToken.None);

        r.IsSuccess.Should().BeTrue();
        (await _ctx.TableLocks.AnyAsync(l => l.TableId == _tableId)).Should().BeTrue(); // A still holds it
    }

    [Fact]
    public async Task Guard_RejectsNonHolder_AcceptsHolder()
    {
        await Acquire(_staffA);
        var guard = new TableOperationGuard(_ctx, Clock(), Config());

        (await guard.EnsureHeldAsync(_tableId, _staffB, CancellationToken.None)).IsFailure.Should().BeTrue();

        var held = await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None);
        held.IsSuccess.Should().BeTrue();
    }

    /// <summary>
    ///     A cashier who idled past the TTL and comes back must not be blocked: nobody
    ///     else took the table, so the guard revives their own lock instead of refusing.
    ///     Before 2026-08-08 this returned NotHeld, and clients papered over it by
    ///     re-acquiring before every single write.
    /// </summary>
    [Fact]
    public async Task Guard_RevivesOwnStaleLock()
    {
        await Acquire(_staffA);
        var row = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        row.LastHeartbeatAt = DateTime.UtcNow.AddSeconds(-(ITableOperationGuard.DefaultTtlSeconds + 5));
        await _ctx.SaveChangesAsync();

        var guard = new TableOperationGuard(_ctx, Clock(), Config());
        (await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None)).IsSuccess.Should().BeTrue();

        await _ctx.SaveChangesAsync();
        var after = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        after.StaffAccountId.Should().Be(_staffA);
        after.LastHeartbeatAt.Should().BeAfter(DateTime.UtcNow.AddSeconds(-5));
    }

    /// <summary>Nobody has ever locked this table — the write creates the row.</summary>
    [Fact]
    public async Task Guard_CreatesLockWhenNoneExists()
    {
        var guard = new TableOperationGuard(_ctx, Clock(), Config());
        (await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None)).IsSuccess.Should().BeTrue();

        await _ctx.SaveChangesAsync();
        var row = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        row.StaffAccountId.Should().Be(_staffA);
    }

    [Fact]
    public async Task Guard_TwoContextsContendingForMissingRow_ReturnsDomainConflict()
    {
        await using var contextA = new ApplicationDbContext(_options);
        await using var contextB = new ApplicationDbContext(_options);
        var guardA = new TableOperationGuard(contextA, Clock(), Config());
        var guardB = new TableOperationGuard(contextB, Clock(), Config());

        Result[] results = await Task.WhenAll(
            guardA.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None),
            guardB.EnsureHeldAsync(_tableId, _staffB, CancellationToken.None));

        results.Count(result => result.IsSuccess).Should().Be(1);
        results.Single(result => result.IsFailure).Error.Code.Should().Be("TableLock.HeldByOther");
        (await _ctx.TableLocks.CountAsync(row => row.TableId == _tableId)).Should().Be(1);
    }

    [Fact]
    public async Task TransactionPipeline_FailedResult_RollsBackAtomicGuardAcquisition()
    {
        var behavior = new TransactionPipelineBehavior<FailingCommand, Result>(_ctx);
        var guard = new TableOperationGuard(_ctx, Clock(), Config());

        Result response = await behavior.Handle(
            new FailingCommand(),
            async () =>
            {
                (await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None))
                    .IsSuccess.Should().BeTrue();
                return Result.Failure(TableErrors.NotFound);
            },
            CancellationToken.None);

        response.IsFailure.Should().BeTrue();
        await using var verification = new ApplicationDbContext(_options);
        (await verification.TableLocks.AnyAsync(row => row.TableId == _tableId)).Should().BeFalse();
    }

    /// <summary>
    ///     Đối xứng với test trên: lệnh tự khai ICommitOnFailure giữ lại thứ nó đã ghi.
    ///     Đây là điều PublishEInvoiceNow dựa vào để không mất RetryCount/LastError/định danh VAN.
    /// </summary>
    [Fact]
    public async Task TransactionPipeline_CommitOnFailureCommand_KeepsWritesOnFailedResult()
    {
        var behavior = new TransactionPipelineBehavior<CommitOnFailureCommand, Result>(_ctx);
        var guard = new TableOperationGuard(_ctx, Clock(), Config());

        Result response = await behavior.Handle(
            new CommitOnFailureCommand(),
            async () =>
            {
                (await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None))
                    .IsSuccess.Should().BeTrue();
                return Result.Failure(TableErrors.NotFound);
            },
            CancellationToken.None);

        response.IsFailure.Should().BeTrue();
        await using var verification = new ApplicationDbContext(_options);
        (await verification.TableLocks.AnyAsync(row => row.TableId == _tableId)).Should().BeTrue();
    }

    /// <summary>Left expired by someone else counts as abandoned — take it.</summary>
    [Fact]
    public async Task Guard_TakesOverAnotherStaffsStaleLock()
    {
        await Acquire(_staffB);
        var row = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        row.LastHeartbeatAt = DateTime.UtcNow.AddSeconds(-(ITableOperationGuard.DefaultTtlSeconds + 5));
        await _ctx.SaveChangesAsync();

        var guard = new TableOperationGuard(_ctx, Clock(), Config());
        (await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None)).IsSuccess.Should().BeTrue();

        await _ctx.SaveChangesAsync();
        (await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId))
            .StaffAccountId.Should().Be(_staffA);
    }

    [Fact]
    public async Task Guard_HonorsConfiguredTtl()
    {
        await Acquire(_staffB);
        // Age the lock to 90s — beyond a configured 30s TTL but within the 60s default.
        var row = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        row.LastHeartbeatAt = DateTime.UtcNow.AddSeconds(-90);
        await _ctx.SaveChangesAsync();

        var config = Substitute.For<Rpom.Application.Abstraction.Configuration.IConfigValueService>();
        config.GetAsync("table.lock_ttl_seconds", Arg.Any<CancellationToken>()).Returns("30");
        var guard = new TableOperationGuard(_ctx, Clock(), config);

        // 90s old against a 30s TTL: B counts as gone, so A may take the table.
        (await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None)).IsSuccess.Should().BeTrue();
    }

    /// <summary>The same age under a longer TTL still counts as live — A must be refused.</summary>
    [Fact]
    public async Task Guard_RefusesWhileAnotherStaffIsStillLive()
    {
        await Acquire(_staffB);
        var row = await _ctx.TableLocks.FirstAsync(l => l.TableId == _tableId);
        row.LastHeartbeatAt = DateTime.UtcNow.AddSeconds(-90);
        await _ctx.SaveChangesAsync();

        var config = Substitute.For<Rpom.Application.Abstraction.Configuration.IConfigValueService>();
        config.GetAsync("table.lock_ttl_seconds", Arg.Any<CancellationToken>()).Returns("300");
        var guard = new TableOperationGuard(_ctx, Clock(), config);

        var result = await guard.EnsureHeldAsync(_tableId, _staffA, CancellationToken.None);
        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("TableLock.HeldByOther");
    }

    [Fact]
    public async Task Restaurant_AcquireThroughSecondary_CreatesOnlyCanonicalPrimaryLock()
    {
        var result = await Acquire(
            _staffA, tableId: _secondaryTableId, mode: TicketTableMode.Restaurant);

        result.IsSuccess.Should().BeTrue();
        result.Value.TableId.Should().Be(_tableId);
        (await _ctx.TableLocks.Select(x => x.TableId).ToListAsync()).Should().Equal(_tableId);
    }

    [Fact]
    public async Task Restaurant_ReleaseThroughSecondary_RemovesCanonicalPrimaryLock()
    {
        await Acquire(_staffA, tableId: _secondaryTableId, mode: TicketTableMode.Restaurant);
        var handler = new ReleaseTableLock.Handler(
            _ctx,
            Staff(_staffA),
            Substitute.For<IVersionService>(),
            ModeService(TicketTableMode.Restaurant));

        var result = await handler.Handle(
            new ReleaseTableLock.Command(_secondaryTableId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await _ctx.TableLocks.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task QuickService_AcquireLocksRequestedPhysicalTable()
    {
        var result = await Acquire(
            _staffA, tableId: _secondaryTableId, mode: TicketTableMode.QuickService);

        result.Value.TableId.Should().Be(_secondaryTableId);
        (await _ctx.TableLocks.Select(x => x.TableId).ToListAsync()).Should().Equal(_secondaryTableId);
    }

    // ---------- helpers ----------

    private sealed record FailingCommand : ICommand;

    private sealed record CommitOnFailureCommand : ICommand, ICommitOnFailure;

    private Task<Rpom.Domain.Common.Result<AcquireTableLock.Response>> Acquire(
        int staffId,
        IVersionService? version = null,
        int? tableId = null,
        TicketTableMode mode = TicketTableMode.QuickService,
        int? configuredTtlSeconds = null)
        => new AcquireTableLock.Handler(
                _ctx, Staff(staffId), Clock(),
                version ?? Substitute.For<IVersionService>(), Config(configuredTtlSeconds), ModeService(mode),
                new TableOperationGuard(_ctx, Clock(), Config(configuredTtlSeconds)))
            .Handle(new AcquireTableLock.Command(tableId ?? _tableId), CancellationToken.None);

    private static ITicketTableModeService ModeService(TicketTableMode mode)
    {
        var service = Substitute.For<ITicketTableModeService>();
        service.GetModeAsync(Arg.Any<CancellationToken>()).Returns(mode);
        return service;
    }

    private ICurrentStaff Staff(int staffId)
    {
        var s = Substitute.For<ICurrentStaff>();
        s.StaffAccountId.Returns(staffId);
        return s;
    }

    private static IDateTimeProvider Clock()
    {
        var c = Substitute.For<IDateTimeProvider>();
        c.UtcNow.Returns(_ => DateTime.UtcNow);
        return c;
    }

    // Returns null for every code → GetIntAsync falls back to DefaultTtlSeconds (60).
    private static Rpom.Application.Abstraction.Configuration.IConfigValueService Config(
        int? configuredTtlSeconds = null)
    {
        var c = Substitute.For<Rpom.Application.Abstraction.Configuration.IConfigValueService>();
        c.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(
            configuredTtlSeconds?.ToString());
        return c;
    }

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a = new StaffAccount { Username = "a", PasswordHash = "x", FullName = "Nhân viên A", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var b = new StaffAccount { Username = "b", PasswordHash = "x", FullName = "Nhân viên B", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var counter = new Counter { Name = "C", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var area = new Area { Counter = counter, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 0m, ServiceChargeVatPercent = 0m, CreatedAt = now, UpdatedAt = now };
        var table = new Table { Area = area, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var secondary = new Table { Area = area, Code = "T02", SeatCount = 4, Status = TableStatus.Occupied, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var shift = new Shift { Code = "S", Name = "Shift", BeginTime = new TimeOnly(0, 0), EndTime = new TimeOnly(23, 59), IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(role, a, b, counter, area, table, secondary, shift);
        await _ctx.SaveChangesAsync();
        var drawer = new CashDrawerSession { CounterId = counter.Id, ShiftId = shift.Id, OpenedByStaffAccountId = a.Id, Status = CashDrawerStatus.Open, OpeningCash = 0m, OpenedAt = now, CreatedAt = now, UpdatedAt = now };
        _ctx.CashDrawerSessions.Add(drawer);
        await _ctx.SaveChangesAsync();
        var ticket = new Ticket { Code = "TK-LOCK", TableId = table.Id, AreaId = area.Id, CounterId = counter.Id, CashDrawerSessionId = drawer.Id, ShiftId = shift.Id, GuestCount = 2, WaiterStaffId = a.Id, Status = TicketStatus.Open, OpenedAt = now, CreatedAt = now, UpdatedAt = now };
        _ctx.Tickets.Add(ticket);
        await _ctx.SaveChangesAsync();
        _ctx.TicketTableAssignments.AddRange(
            new TicketTableAssignment { TicketId = ticket.Id, TableId = table.Id, IsPrimary = true, AssignedAt = now },
            new TicketTableAssignment { TicketId = ticket.Id, TableId = secondary.Id, IsPrimary = false, AssignedAt = now });
        await _ctx.SaveChangesAsync();
        _staffA = a.Id; _staffB = b.Id; _tableId = table.Id; _secondaryTableId = secondary.Id;
    }
}
