using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Versioning;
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
        var version = Substitute.For<IVersionService>();
        return new MarkLateOrderItems.Handler(seed.Ctx, clock, config, version);
    }

    [Fact]
    public async Task MarksPendingLine_PastItemThreshold_AsLate()
    {
        long lateId = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 20);
        long freshId = await seed.AddPendingLineAsync(seed.ItemSlowId, Now, minutesAgo: 3);

        var res = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        // At least the FAST line this test created; SLOW (3 min < 15 fallback) must not count.
        // Fixture is shared → other tests' rows may accumulate, so assert >= not an exact count.
        res.Value.LineCount.Should().BeGreaterThanOrEqualTo(1);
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

    [Fact]
    public async Task ExactlyAtThreshold_IsNotLate()
    {
        // FAST PrepMinutes=5; sent exactly 5 min ago → elapsed == threshold.
        // Condition is strict '>', so an exact match must NOT be flagged late.
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 5);

        var res = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsLate.Should().BeFalse();
    }

    [Fact]
    public async Task MarksPendingComponent_PastParentThreshold_AsLate()
    {
        // SET_MENU container has KitchenStationId=null → not itself scanned. Its component is
        // kitchen-routed and clocks from the parent's SentAt. Parent sent 20 min ago;
        // component item PrepMinutes=5 → 20 > 5 → component IsLate.
        var parent = new OrderItem
        {
            OrderId = seed.OrderId, TicketId = seed.TicketId, ItemId = seed.ItemSlowId,
            ItemCode = "SET", ItemName = "Combo", UomId = 1, UomCode = "PLATE", UomName = "Đĩa",
            Quantity = 1, KitchenStationId = null, Status = OrderItemStatus.Pending,
            SentAt = Now.AddMinutes(-20), CreatedAt = Now.AddMinutes(-20), UpdatedAt = Now.AddMinutes(-20)
        };
        seed.Ctx.OrderItems.Add(parent);
        await seed.Ctx.SaveChangesAsync();

        var comp = new OrderItemDetail
        {
            OrderItemId = parent.Id, ItemId = seed.ItemFastId, ItemName = "Món nhanh",
            ComponentType = "MAIN_COMPONENT", Quantity = 1,
            KitchenStationId = seed.StationId, Status = OrderItemStatus.Pending,
            UpdatedAt = Now.AddMinutes(-20)
        };
        seed.Ctx.OrderItemDetails.Add(comp);
        await seed.Ctx.SaveChangesAsync();

        var res = await Handler().Handle(new MarkLateOrderItems.Command(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.ComponentCount.Should().BeGreaterThanOrEqualTo(1);
        (await seed.Ctx.OrderItemDetails.AsNoTracking().FirstAsync(d => d.Id == comp.Id)).IsLate.Should().BeTrue();
    }
}
