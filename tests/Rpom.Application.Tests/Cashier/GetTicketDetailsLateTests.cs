using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Pricing;
using Rpom.Application.Cashier.GetTicketDetails;
using Rpom.Application.Tests.Kitchen;

namespace Rpom.Application.Tests.Cashier;

public sealed class GetTicketDetailsLateTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task TicketDetails_ExposeIsLate_AndLateMinutes()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 40);
        var oi = await seed.Ctx.OrderItems.FirstAsync(o => o.Id == id);
        oi.IsLate = true;
        oi.LateMinutes = 35;
        await seed.Ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var rc = Substitute.For<IRoundingConfig>();
        foreach (var kv in RoundingKeys.Defaults)
        {
            rc.GetDigits(kv.Key).Returns(kv.Value);
        }

        var res = await new GetTicketDetails.Handler(seed.Ctx, clock, rc)
            .Handle(new GetTicketDetails.Query(seed.TicketId), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var batch = res.Value.OrderedItems.First(b => b.OrderId == seed.OrderId);
        batch.IsLate.Should().BeTrue();
        var line = batch.Items.First(i => i.OrderItemId == id);
        line.IsLate.Should().BeTrue();
        line.LateMinutes.Should().Be(35);
    }
}
