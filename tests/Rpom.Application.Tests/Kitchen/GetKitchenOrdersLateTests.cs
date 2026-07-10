using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Kitchen.GetKitchenOrders;

namespace Rpom.Application.Tests.Kitchen;

public sealed class GetKitchenOrdersLateTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 11, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Board_ExposesIsLate_OnItemAndOrder()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 40);
        var oi = await seed.Ctx.OrderItems.FindAsync(id);
        oi!.IsLate = true;
        await seed.Ctx.SaveChangesAsync();

        var staff = Substitute.For<ICurrentStaff>();
        staff.KitchenStationId.Returns(seed.StationId);

        var res = await new GetKitchenOrders.Handler(seed.Ctx, staff)
            .Handle(new GetKitchenOrders.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var order = res.Value.Areas.SelectMany(a => a.Orders).First(o => o.OrderId == seed.OrderId);
        order.IsLate.Should().BeTrue();
        order.Items.Should().Contain(i => i.Id == id && i.IsLate);
    }
}
