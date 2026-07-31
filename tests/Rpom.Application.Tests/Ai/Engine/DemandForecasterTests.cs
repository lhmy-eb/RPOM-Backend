using FluentAssertions;
using Rpom.Application.Ai.LockSuggestions.Engine;

namespace Rpom.Application.Tests.Ai.Engine;

public sealed class DemandForecasterTests
{
    private static readonly DateTime Mon18 = new(2026, 7, 27, 18, 0, 0); // a Monday

    [Fact] // same weekday+hour in history drives the slot forecast
    public void UsesWeekdayHourAverage()
    {
        var history = new[]
        {
            new SaleRecord(ItemId: 1, Qty: 4, At: Mon18.AddDays(-7)),   // last Monday 18:00
            new SaleRecord(1, 2, Mon18.AddDays(-14)),                    // Monday before, 18:00
        };
        // horizon = Monday 18:00 → 19:00 (one slot)
        var f = DemandForecaster.Forecast(history, from: Mon18, until: Mon18.AddHours(1));
        f[1].Should().Be(3m); // avg(4,2)
    }

    [Fact] // slot with no same-weekday data falls back to the overall hour-of-day average
    public void FallsBackToHourAverage()
    {
        var history = new[] { new SaleRecord(1, 6, Mon18.AddDays(-1)) }; // Sunday 18:00 only
        var f = DemandForecaster.Forecast(history, Mon18, Mon18.AddHours(1));
        f[1].Should().Be(6m);
    }

    [Fact] // no history at all → empty forecast, never an invented number
    public void EmptyHistory_EmptyForecast()
    {
        var f = DemandForecaster.Forecast([], Mon18, Mon18.AddHours(2));
        f.Should().BeEmpty();
    }

    [Fact] // multi-hour horizon sums the slots
    public void SumsAcrossHorizonSlots()
    {
        var history = new[]
        {
            new SaleRecord(1, 4, Mon18.AddDays(-7)),               // Mon 18:00
            new SaleRecord(1, 2, Mon18.AddDays(-7).AddHours(1)),   // Mon 19:00
        };
        var f = DemandForecaster.Forecast(history, Mon18, Mon18.AddHours(2));
        f[1].Should().Be(6m);
    }
}
