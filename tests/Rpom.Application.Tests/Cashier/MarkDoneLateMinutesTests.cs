using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.MarkDoneOrderItem;
using Rpom.Application.Tests.Kitchen;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Cashier;

public sealed class MarkDoneLateMinutesTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 10, 18, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MarkDone_FreezesLateMinutes_FromSentAtToDoneAt_MinusPrep()
    {
        // FAST item PrepMinutes=5; sent 18 min before Now → LateMinutes = 18 - 5 = 13.
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 18);
        var oi = await seed.Ctx.OrderItems.FirstAsync(o => o.Id == id);
        oi.Status = OrderItemStatus.Ready;
        await seed.Ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(1);
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        var version = Substitute.For<IVersionService>();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync("kitchen.late_threshold_minutes", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("15"));

        var handler = new MarkDoneOrderItem.Handler(seed.Ctx, staff, clock, guard, version, config);
        var res = await handler.Handle(new MarkDoneOrderItem.Command(seed.TicketId, [id]), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).LateMinutes.Should().Be(13);
    }
}
