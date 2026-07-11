using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.RushOrderItem;
using Rpom.Application.Tests.Kitchen;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Cashier;

/// <summary>
///     Rush is only allowed on lines that are currently late (workflow: you cannot rush a dish that
///     is not yet overdue). Un-rushing is always allowed regardless of late state.
/// </summary>
public sealed class RushOrderItemLateGateTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 11, 0, 0, DateTimeKind.Utc);

    private RushOrderItem.Handler Handler()
    {
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(1);
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        var version = Substitute.For<IVersionService>();
        return new RushOrderItem.Handler(seed.Ctx, staff, clock, guard, version);
    }

    [Fact]
    public async Task RushOn_LateLine_Succeeds()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 40);
        var oi = await seed.Ctx.OrderItems.FirstAsync(o => o.Id == id);
        oi.IsLate = true;
        await seed.Ctx.SaveChangesAsync();

        var res = await Handler().Handle(new RushOrderItem.Command(seed.TicketId, [id], Rush: true), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsRushed.Should().BeTrue();
    }

    [Fact]
    public async Task RushOn_NotLateLine_Fails_NotLate()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 1); // fresh, IsLate stays false

        var res = await Handler().Handle(new RushOrderItem.Command(seed.TicketId, [id], Rush: true), CancellationToken.None);

        res.IsFailure.Should().BeTrue();
        res.Error.Should().Be(OrderItemErrors.NotLate);
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsRushed.Should().BeFalse();
    }

    [Fact]
    public async Task RushOff_NotLateLine_Succeeds()
    {
        long id = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 1);
        var oi = await seed.Ctx.OrderItems.FirstAsync(o => o.Id == id);
        oi.IsRushed = true; // already rushed, not late
        await seed.Ctx.SaveChangesAsync();

        var res = await Handler().Handle(new RushOrderItem.Command(seed.TicketId, [id], Rush: false), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        (await seed.Ctx.OrderItems.AsNoTracking().FirstAsync(o => o.Id == id)).IsRushed.Should().BeFalse();
    }
}
