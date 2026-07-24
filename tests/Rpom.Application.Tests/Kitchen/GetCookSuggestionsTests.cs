using FluentAssertions;
using NSubstitute;
using Rpom.Application.Abstraction.Clock;
using Rpom.Application.Abstraction.Configuration;
using Rpom.Application.Abstraction.Kitchen;
using Rpom.Application.Abstraction.User;
using Rpom.Application.Kitchen.CookSuggestions;
using Rpom.Domain.Sales;

namespace Rpom.Application.Tests.Kitchen;

public sealed class GetCookSuggestionsTests(LateTestSeed seed) : IClassFixture<LateTestSeed>
{
    private static readonly DateTime Now = new(2026, 7, 20, 12, 30, 0, DateTimeKind.Utc);

    private GetCookSuggestions.Handler Handler()
    {
        var staff = Substitute.For<ICurrentStaff>();
        staff.KitchenStationId.Returns(seed.StationId);

        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);

        var estimator = Substitute.For<ICookTimeEstimator>();
        estimator.GetMedianMinutesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns(ci => (IReadOnlyDictionary<int, double>)ci.Arg<IReadOnlyCollection<int>>()
                .ToDictionary(id => id, id => id == seed.ItemFastId ? 3.0 : 15.0));

        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));
        // Wide window so both rows under test survive other tests' accumulated rows.
        config.GetAsync("kitchen.atc.top_n", Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("100"));
        config.GetAsync("kitchen.atc.k", Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("1"));

        return new GetCookSuggestions.Handler(seed.Ctx, staff, estimator, clock, config);
    }

    [Fact]
    public async Task RanksQuickNearDue_AboveSlowWithSlack()
    {
        // FAST: PrepMinutes=5, sent 4' ago -> due in 1', p=3 -> urgent and cheap, high ATC score.
        // SLOW: PrepMinutes=null -> falls back to 15, sent 1' ago -> plenty of slack, p=15 -> low score.
        long quickId = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 4);
        long slowId = await seed.AddPendingLineAsync(seed.ItemSlowId, Now, minutesAgo: 1);

        var res = await Handler().Handle(new GetCookSuggestions.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var ids = res.Value.Suggestions.Where(s => !s.IsSetComponent).Select(s => s.Id).ToList();
        ids.Should().Contain(quickId).And.Contain(slowId);
        ids.IndexOf(quickId).Should().BeLessThan(ids.IndexOf(slowId));
    }

    [Fact]
    public async Task RanksAreOneBasedAndContiguous()
    {
        await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 6);

        var res = await Handler().Handle(new GetCookSuggestions.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Suggestions.Should().NotBeEmpty();
        res.Value.Suggestions.Select(s => s.Rank)
            .Should().BeEquivalentTo(Enumerable.Range(1, res.Value.Suggestions.Count), o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task DisabledFlag_ReturnsEmpty()
    {
        await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 4);

        var staff = Substitute.For<ICurrentStaff>();
        staff.KitchenStationId.Returns(seed.StationId);
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var estimator = Substitute.For<ICookTimeEstimator>();
        estimator.GetMedianMinutesAsync(Arg.Any<IReadOnlyCollection<int>>(), Arg.Any<CancellationToken>())
            .Returns((IReadOnlyDictionary<int, double>)new Dictionary<int, double>());
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));
        config.GetAsync("kitchen.atc.enabled", Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>("false"));

        var res = await new GetCookSuggestions.Handler(seed.Ctx, staff, estimator, clock, config)
            .Handle(new GetCookSuggestions.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Suggestions.Should().BeEmpty();
    }

    [Fact]
    public async Task NoStationSelected_Fails()
    {
        var staff = Substitute.For<ICurrentStaff>();
        staff.KitchenStationId.Returns((int?)null);
        var clock = Substitute.For<IDateTimeProvider>();
        clock.UtcNow.Returns(Now);
        var estimator = Substitute.For<ICookTimeEstimator>();
        var config = Substitute.For<IConfigValueService>();
        config.GetAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(Task.FromResult<string?>(null));

        var res = await new GetCookSuggestions.Handler(seed.Ctx, staff, estimator, clock, config)
            .Handle(new GetCookSuggestions.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task SetMenuComponent_AppearsAsSuggestion()
    {
        // SET_MENU container has KitchenStationId=null; its kitchen-routed component
        // must still surface as a candidate (mirrors LateOrderItems' component handling).
        var slowItem = await seed.Ctx.Items.FindAsync(seed.ItemSlowId);
        var fastItem = await seed.Ctx.Items.FindAsync(seed.ItemFastId);

        var parent = new OrderItem
        {
            OrderId = seed.OrderId, TicketId = seed.TicketId, ItemId = seed.ItemSlowId,
            ItemCode = slowItem!.Code, ItemName = slowItem.Name, UomId = slowItem.BaseUomId,
            UomCode = "PLATE", UomName = "Đĩa", Quantity = 1, KitchenStationId = null,
            Status = OrderItemStatus.Pending, SentAt = Now.AddMinutes(-5),
            CreatedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-5)
        };
        seed.Ctx.OrderItems.Add(parent);
        await seed.Ctx.SaveChangesAsync();

        var comp = new OrderItemDetail
        {
            OrderItemId = parent.Id, ItemId = seed.ItemFastId, ItemName = fastItem!.Name,
            ComponentType = "MAIN_COMPONENT", Quantity = 1,
            KitchenStationId = seed.StationId, Status = OrderItemStatus.Pending,
            UpdatedAt = Now.AddMinutes(-5)
        };
        seed.Ctx.OrderItemDetails.Add(comp);
        await seed.Ctx.SaveChangesAsync();

        var res = await Handler().Handle(new GetCookSuggestions.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        var suggestion = res.Value.Suggestions.FirstOrDefault(s => s.IsSetComponent && s.Id == comp.Id);
        suggestion.Should().NotBeNull();
        suggestion!.ParentOrderItemId.Should().Be(parent.Id);
    }

    [Fact]
    public async Task RefundLine_IsExcluded()
    {
        // Damaged-dish refund pattern: negative-Quantity row with OriginalOrderItemId set.
        // The candidate query filters these out — must never surface as a suggestion.
        long normalId = await seed.AddPendingLineAsync(seed.ItemFastId, Now, minutesAgo: 5);

        var fastItem = await seed.Ctx.Items.FindAsync(seed.ItemFastId);
        var refund = new OrderItem
        {
            OrderId = seed.OrderId, TicketId = seed.TicketId, ItemId = seed.ItemFastId,
            ItemCode = fastItem!.Code, ItemName = fastItem.Name, UomId = fastItem.BaseUomId,
            UomCode = "PLATE", UomName = "Đĩa", Quantity = -1, KitchenStationId = seed.StationId,
            Status = OrderItemStatus.Pending, SentAt = Now.AddMinutes(-5),
            CreatedAt = Now.AddMinutes(-5), UpdatedAt = Now.AddMinutes(-5),
            OriginalOrderItemId = normalId
        };
        seed.Ctx.OrderItems.Add(refund);
        await seed.Ctx.SaveChangesAsync();

        var res = await Handler().Handle(new GetCookSuggestions.Query(), CancellationToken.None);

        res.IsSuccess.Should().BeTrue();
        res.Value.Suggestions.Select(s => s.Id).Should().NotContain(refund.Id);
    }
}
