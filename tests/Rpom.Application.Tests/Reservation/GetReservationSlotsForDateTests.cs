using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;
using Rpom.Application.Reservation.GetReservationSlotsForDate;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Reservation;

/// <summary>
///     Bookable wall-clock marks for one calendar date, pooled from every active shift. The shift a
///     mark came from is not exposed: the reservation screen asks "what can I book on this date".
/// </summary>
public sealed class GetReservationSlotsForDateTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db =
        new PostgreSqlBuilder().WithImage("pgvector/pgvector:pg17").Build();
    private ApplicationDbContext _ctx = null!;

    private static readonly DateOnly Target = new(2026, 8, 17);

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
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task DayShift_ContributesItsOwnMarks()
    {
        await SeedShift("A", new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);

        var res = await Handle(60);

        res.IsSuccess.Should().BeTrue();
        res.Value.Slots.Should().Equal("06:00", "07:00");
    }

    [Fact]
    public async Task OvernightShift_SplitsAcrossTwoDates()
    {
        // 22:00 → 02:00. The run starting the day BEFORE the target contributes 00:00 and 01:00;
        // the run starting ON the target contributes 22:00 and 23:00. Both belong to the target date.
        await SeedShift("N", new TimeOnly(22, 0), new TimeOnly(2, 0), isNextDay: true);

        var res = await Handle(60);

        res.Value.Slots.Should().Equal("00:00", "01:00", "22:00", "23:00");
    }

    [Fact]
    public async Task AllShifts_ArePooledSortedAndDeduplicated()
    {
        await SeedShift("M", new TimeOnly(6, 0), new TimeOnly(14, 0), isNextDay: false);
        await SeedShift("A", new TimeOnly(14, 0), new TimeOnly(22, 0), isNextDay: false);
        await SeedShift("N", new TimeOnly(22, 0), new TimeOnly(6, 0), isNextDay: true);

        var res = await Handle(120);

        // Wall clock across the target date, every two hours, with no repeats where shifts meet.
        res.Value.Slots.Should().Equal(
            "00:00", "02:00", "04:00", "06:00", "08:00", "10:00",
            "12:00", "14:00", "16:00", "18:00", "20:00", "22:00");
    }

    [Fact]
    public async Task OverlappingShifts_DoNotRepeatAMark()
    {
        await SeedShift("A", new TimeOnly(6, 0), new TimeOnly(10, 0), isNextDay: false);
        await SeedShift("B", new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);

        var res = await Handle(60);

        res.Value.Slots.Should().Equal("06:00", "07:00", "08:00", "09:00");
    }

    [Fact]
    public async Task InactiveShift_IsIgnored()
    {
        await SeedShift("A", new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);
        await SeedShift("Z", new TimeOnly(12, 0), new TimeOnly(14, 0), isNextDay: false, isActive: false);

        var res = await Handle(60);

        res.Value.Slots.Should().Equal("06:00", "07:00");
    }

    [Fact]
    public async Task NoActiveShift_ReturnsNothingRatherThanFailing()
    {
        var res = await Handle(60);

        res.IsSuccess.Should().BeTrue();
        res.Value.Slots.Should().BeEmpty();
    }

    [Fact]
    public async Task InvalidGap_Fails()
    {
        await SeedShift("A", new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);

        var res = await Handle(0);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.TimeSlotGapInvalid");
    }

    private async Task<Rpom.Domain.Common.Result<GetReservationSlotsForDate.Response>> Handle(int gapMinutes) =>
        await new GetReservationSlotsForDate.Handler(_ctx, Config(gapMinutes))
            .Handle(new GetReservationSlotsForDate.Query(Target), CancellationToken.None);

    private async Task SeedShift(string code, TimeOnly begin, TimeOnly end, bool isNextDay, bool isActive = true)
    {
        var now = DateTime.UtcNow;
        _ctx.Shifts.Add(new Shift
        {
            Code = code, Name = code, BeginTime = begin, EndTime = end, IsNextDay = isNextDay,
            IsActive = isActive, CreatedAt = now, UpdatedAt = now
        });
        await _ctx.SaveChangesAsync();
    }

    private static IConfigValueService Config(int gapMinutes)
    {
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(ConfigCodes.ReservationTimeSlotGapMinutes, Arg.Any<CancellationToken>())
            .Returns(gapMinutes.ToString());
        return config;
    }
}
