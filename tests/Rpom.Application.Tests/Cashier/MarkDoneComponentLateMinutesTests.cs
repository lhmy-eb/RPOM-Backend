using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Tables;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Abstraction.Versioning;
using Rpom.Application.Cashier.MarkDoneComponent;
using Rpom.Application.Tests.Kitchen;
using Rpom.Domain.Common;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Cashier;

public sealed class MarkDoneComponentLateMinutesTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 5, 10, 30, 0, DateTimeKind.Utc);

    [Fact]
    public async Task MarkDoneComponent_FreezesLateMinutes_FromParentSentAt()
    {
        // Parent sent 30 min ago; component PrepMinutes=5 → 30 - 5 = 25.
        var parent = new OrderItem
        {
            OrderId = seed.OrderId,
            TicketId = seed.TicketId,
            ItemId = seed.ItemSlowId,
            ItemCode = "SET",
            ItemName = "Combo",
            UomId = 1,
            UomCode = "PLATE",
            UomName = "Dia",
            Quantity = 1,
            KitchenStationId = null,
            Status = OrderItemStatus.Processing,
            SentAt = Now.AddMinutes(-30),
            CreatedAt = Now.AddMinutes(-30),
            UpdatedAt = Now.AddMinutes(-30)
        };
        seed.Ctx.OrderItems.Add(parent);
        await seed.Ctx.SaveChangesAsync();

        var comp = new OrderItemDetail
        {
            OrderItemId = parent.Id,
            ItemId = seed.ItemFastId,
            ItemName = "Mon nhanh",
            ComponentType = "MAIN_COMPONENT",
            Quantity = 1,
            KitchenStationId = seed.StationId,
            Status = OrderItemStatus.Ready,
            UpdatedAt = Now.AddMinutes(-30)
        };
        seed.Ctx.OrderItemDetails.Add(comp);
        await seed.Ctx.SaveChangesAsync();

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var staff = Substitute.For<ICurrentStaff>();
        staff.StaffAccountId.Returns(1);
        var guard = Substitute.For<ITableOperationGuard>();
        guard.EnsureHeldAsync(Arg.Any<int>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        var version = Substitute.For<IVersionService>();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync("kitchen.late_threshold_minutes", Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("15"));

        var handler = new MarkDoneComponent.Handler(seed.Ctx, staff, clock, guard, version, config);
        var res = await handler.Handle(
            new MarkDoneComponent.Command(seed.TicketId, [comp.Id]), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var saved = await seed.Ctx.OrderItemDetails.AsNoTracking().FirstAsync(d => d.Id == comp.Id);
        saved.LateMinutes.Should().Be(25);
    }
}
