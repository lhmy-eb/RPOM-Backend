using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Kitchen.MarkLateOrderItems;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Kitchen;

public sealed class MarkLateOrderItemsTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 10, 20, 0, DateTimeKind.Utc);

    private MarkLateOrderItems.Handler Handler()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync("kitchen.late_threshold_minutes", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("15"));
        return new MarkLateOrderItems.Handler(seed.Ctx, clock, config);
    }

    [Fact]
    public async Task MarksPendingLine_PastItemThreshold_AsLate()
    {
        long lateId = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 20);
        long freshId = await seed.AddPendingLineAsync(seed.ItemSlowId, Now, minutesAgo: 3);

        var res = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == lateId)).IsLate.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == freshId)).IsLate.Should().BeFalse();
    }

    [Fact]
    public async Task IsIdempotent_DoesNotRestampAlreadyLate()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 30);

        await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsLate.Should().BeTrue();

        var res2 = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);
        res2.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsLate.Should().BeTrue();
    }
}
