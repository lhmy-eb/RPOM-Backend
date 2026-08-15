using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using NSubstitute;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Configuration;
using Rpom.Application.Lookups.GetShiftReservationSlots;
using Rpom.Domain.Operations;
using Rpom.Infrastructure.Database;
using Testcontainers.PostgreSql;

namespace Rpom.Application.Tests.Lookups;

/// <summary>Reservation time marks from a shift's Begin/End, stepped by the configured gap; slots as "HH:mm".</summary>
public sealed class GetShiftReservationSlotsTests : IAsyncLifetime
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
    }

    public async Task DisposeAsync()
    {
        await _ctx.DisposeAsync();
        await _db.DisposeAsync();
    }

    [Fact]
    public async Task EvenDivision_LastMarkPlusGapEqualsEnd()
    {
        int id = await SeedShift(new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);

        var res = await new GetShiftReservationSlots.Handler(_ctx, Config(30))
            .Handle(new GetShiftReservationSlots.Query(id), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Slots.Should().Equal("06:00", "06:30", "07:00", "07:30");
    }

    [Fact]
    public async Task UnevenGap_ExcludesMarkThatReachesOrPassesEnd()
    {
        int id = await SeedShift(new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);

        var res = await new GetShiftReservationSlots.Handler(_ctx, Config(45))
            .Handle(new GetShiftReservationSlots.Query(id), CancellationToken.None);

        // 06:00, 06:45, 07:30 (07:30+45=08:15 ≥ 08:00 so it's the last; 08:15 not created).
        res.Value.Slots.Should().Equal("06:00", "06:45", "07:30");
    }

    [Fact]
    public async Task OvernightShift_WrapsPastMidnight()
    {
        int id = await SeedShift(new TimeOnly(22, 0), new TimeOnly(2, 0), isNextDay: true);

        var res = await new GetShiftReservationSlots.Handler(_ctx, Config(60))
            .Handle(new GetShiftReservationSlots.Query(id), CancellationToken.None);

        res.Value.Slots.Should().Equal("22:00", "23:00", "00:00", "01:00");
    }

    [Fact]
    public async Task InvalidGap_Fails()
    {
        int id = await SeedShift(new TimeOnly(6, 0), new TimeOnly(8, 0), isNextDay: false);

        var res = await new GetShiftReservationSlots.Handler(_ctx, Config(0))
            .Handle(new GetShiftReservationSlots.Query(id), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Reservation.TimeSlotGapInvalid");
    }

    [Fact]
    public async Task ShiftNotFound_Fails()
    {
        var res = await new GetShiftReservationSlots.Handler(_ctx, Config(30))
            .Handle(new GetShiftReservationSlots.Query(999999), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Code.Should().Be("Shift.NotFound");
    }

    private async Task<int> SeedShift(TimeOnly begin, TimeOnly end, bool isNextDay)
    {
        var now = DateTime.UtcNow;
        var shift = new Shift
        {
            Code = "S", Name = "Ca", BeginTime = begin, EndTime = end, IsNextDay = isNextDay,
            IsActive = true, CreatedAt = now, UpdatedAt = now
        };
        _ctx.Shifts.Add(shift);
        await _ctx.SaveChangesAsync();
        return shift.Id;
    }

    private static IConfigValueService Config(int gapMinutes)
    {
        var c = Substitute.For<IConfigValueService>();
        c.GetAsync(ConfigCodes.ReservationTimeSlotGapMinutes, Arg.Any<CancellationToken>())
            .Returns(gapMinutes.ToString());
        return c;
    }
}
