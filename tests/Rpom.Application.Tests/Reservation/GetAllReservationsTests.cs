using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Configuration;
using Rpom.Application.Reservation.GetAllReservations;
using Rpom.Domain.Access;
using Rpom.Domain.Reservation;
using Rpom.Domain.Restaurant;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Reservation;

public sealed class GetAllReservationsTests : IAsyncLifetime
{
    private static readonly TimeZoneInfo VietnamTimeZone =
        TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();

    private ApplicationDbContext _ctx = null!;
    private int _staffId, _counter1, _counter2, _tableA, _tableC;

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
        await SeedAsync();
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task List_NoCounterFilter_ReturnsAllCounters()
    {
        var target = DateTime.UtcNow.AddDays(2).AddHours(1);
        await CreateAtOn(_counter1, new[] { _tableA }, target, "note-1");
        await CreateAtOn(_counter2, new[] { _tableC }, target, "note-2");

        var res = await new GetAllReservations.Handler(_ctx, Staff(), Clock(), Config())
            .Handle(new GetAllReservations.Query(null, BusinessDate(target), null), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Items.Should().HaveCountGreaterThanOrEqualTo(2);
        res.Value.Items.Should().Contain(i => i.TableIds.Contains(_tableA) && i.Note == "note-1");
        res.Value.Items.Should().Contain(i => i.TableIds.Contains(_tableC) && i.Note == "note-2");
    }

    [Fact]
    public async Task List_CounterFilter_ExcludesOtherCounter()
    {
        var target = DateTime.UtcNow.AddDays(3).AddHours(1);
        await CreateAtOn(_counter1, new[] { _tableA }, target, null);
        await CreateAtOn(_counter2, new[] { _tableC }, target, null);

        var res = await new GetAllReservations.Handler(_ctx, Staff(), Clock(), Config())
            .Handle(new GetAllReservations.Query(_counter1, BusinessDate(target), null), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Items.Should().OnlyContain(i => i.TableIds.Contains(_tableA));
    }

    [Fact]
    public async Task List_DateFilter_ExcludesOtherDays()
    {
        var day5 = DateTime.UtcNow.AddDays(5);
        var targetToday = new DateTime(day5.Year, day5.Month, day5.Day, 10, 0, 0, DateTimeKind.Utc);
        var targetTomorrow = targetToday.AddDays(1);

        await CreateAtOn(_counter1, new[] { _tableA }, targetToday, null);
        await CreateAtOn(_counter1, new[] { _tableA }, targetTomorrow, null);

        var res = await new GetAllReservations.Handler(_ctx, Staff(), Clock(), Config())
            .Handle(new GetAllReservations.Query(null, BusinessDate(targetToday), null),
                CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task List_StatusFilter_ReturnsOnlyMatching()
    {
        var target = DateTime.UtcNow.AddDays(6).AddHours(1);
        long cancelId = await CreateAtOn(_counter1, new[] { _tableA }, target, null);
        await CreateAtOn(_counter2, new[] { _tableC }, target, null);

        var r = await _ctx.Reservations.FirstAsync(x => x.Id == cancelId);
        r.Status = ReservationStatus.Cancelled;
        await _ctx.SaveChangesAsync();

        var res = await new GetAllReservations.Handler(_ctx, Staff(), Clock(), Config())
            .Handle(new GetAllReservations.Query(null, BusinessDate(target), ReservationStatus.Cancelled),
                CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Items.Should().OnlyContain(i => i.Status == ReservationStatus.Cancelled);
        res.Value.Items.Should().Contain(i => i.ReservationId == cancelId);
    }

    [Fact]
    public async Task List_IncludesNote()
    {
        var target = DateTime.UtcNow.AddDays(7).AddHours(1);
        await CreateAtOn(_counter1, new[] { _tableA }, target, "call back before 5pm");

        var res = await new GetAllReservations.Handler(_ctx, Staff(), Clock(), Config())
            .Handle(new GetAllReservations.Query(_counter1, BusinessDate(target), null),
                CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Items.Should().ContainSingle().Which.Note.Should().Be("call back before 5pm");
    }

    // ──────────────────────── helpers ────────────────────────

    private async Task<long> CreateAtOn(int counterId, int[] tableIds, DateTime target, string? note)
    {
        var result = await new Rpom.Application.Reservation.CreateReservation.CreateReservation.Handler(
                _ctx, Staff(), Clock(), Config(), Substitute.For<IVersionService>())
            .Handle(new Rpom.Application.Reservation.CreateReservation.CreateReservation.Command(
                counterId, target, "Long", "0901", 4, note, tableIds), CancellationToken.None);
        result.IsSuccess.Should().BeTrue($"CreateAtOn failed: counter={counterId}, target={target}");
        return result.Value.ReservationId;
    }

    // GetIntAsync is an extension method — mock the underlying GetAsync returning null
    // so the extension method falls back to the default value passed in by the handler.
    private static IConfigValueService Config()
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((string?)null);
        c.GetAsync(ConfigCodes.ReservationMinAdvanceMinutes, Arg.Any<CancellationToken>()).Returns("0");
        return c;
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

    private static DateOnly BusinessDate(DateTime utc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utc, VietnamTimeZone));

    private async Task SeedAsync()
    {
        var now = DateTime.UtcNow;
        var role = new Role { Code = "CASHIER", Name = "Cashier", IsSystemRole = true, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var staff = new StaffAccount { Username = "c", PasswordHash = "x", FullName = "Thu ngân", Role = role, IsActive = true, IsLocked = false, CreatedAt = now, UpdatedAt = now };
        var c1 = new Counter { Name = "C1", DisplayOrder = 1, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var c2 = new Counter { Name = "C2", DisplayOrder = 2, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var a1 = new Area { Counter = c1, Name = "A", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now };
        var a2 = new Area { Counter = c2, Name = "B", DisplayOrder = 1, IsActive = true, ServiceChargePercent = 5m, ServiceChargeVatPercent = 8m, CreatedAt = now, UpdatedAt = now };
        var tA = new Table { Area = a1, Code = "T01", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        var tC = new Table { Area = a2, Code = "T20", SeatCount = 4, Status = TableStatus.Available, IsActive = true, CreatedAt = now, UpdatedAt = now };
        _ctx.AddRange(role, staff, c1, c2, a1, a2, tA, tC);
        await _ctx.SaveChangesAsync();
        _staffId = staff.Id;
        _counter1 = c1.Id;
        _counter2 = c2.Id;
        _tableA = tA.Id;
        _tableC = tC.Id;
    }
}
