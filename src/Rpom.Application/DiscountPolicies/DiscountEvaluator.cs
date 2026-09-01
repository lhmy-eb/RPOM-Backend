using Rpom.Domain.Operations;

namespace Rpom.Application.DiscountPolicies;

/// <summary>
/// Pure (no DB) discount-policy condition evaluator. Given the ticket state and a policy, returns
/// the condition it wins with per ItemId — one match for TICKET_THRESHOLD, up to one per named item
/// for QUANTITY_ITEM. For FIXED-amount conditions, DiscountResolver (called from
/// TicketRecomputeService) still derives the percent used by pricing; the effective amounts here
/// only make mixed PERCENT/FIXED comparisons valid, and their sum is what ranks policies.
/// </summary>
public static class DiscountEvaluator
{
    /// <summary>One item bucket from non-cancelled OrderItems for QUANTITY_ITEM matching.</summary>
    public sealed record ItemBucket(int ItemId, decimal TotalQuantity, decimal TotalLineSubtotal);

    /// <summary>A condition row in the shape the evaluator needs.</summary>
    public sealed record ConditionSpec(
        decimal? ThresholdAmount, int? ItemId, decimal? QuantityThreshold,
        int? AreaId, string ApplyType, decimal DiscountValue);

    /// <summary>One winning condition. ItemId is null for TICKET_THRESHOLD.</summary>
    public sealed record Match(
        int? ItemId, string ApplyType, decimal DiscountValue, decimal EffectiveAmount);

    /// <summary>
    ///     Every condition this policy wins with, plus the total used to rank policies against each
    ///     other. TICKET_THRESHOLD yields exactly one match; QUANTITY_ITEM yields the best condition
    ///     per ItemId, so a policy naming three items can discount all three.
    /// </summary>
    public sealed record Result(IReadOnlyList<Match> Matches, decimal EffectiveDiscountAmount);

    /// <summary>
    /// Evaluate a policy's conditions against the current ticket state. Returns the best-scoring
    /// condition per ItemId plus their summed effective amount, or null if nothing matches.
    /// </summary>
    /// <param name="discountType">TICKET_THRESHOLD or QUANTITY_ITEM.</param>
    /// <param name="daysOfWeek">CSV "1..7" from the policy; null = all days.</param>
    /// <param name="today">Today's day-of-week number (1=Monday .. 7=Sunday).</param>
    /// <param name="ticketSubtotal">Current Ticket.Subtotal.</param>
    /// <param name="ticketAreaId">Current Ticket.AreaId.</param>
    /// <param name="items">Non-cancelled OrderItem buckets grouped by ItemId.</param>
    /// <param name="conditions">Condition rows of the policy.</param>
    public static Result? Evaluate(
        string discountType,
        string? daysOfWeek,
        int today,
        decimal ticketSubtotal,
        int ticketAreaId,
        IReadOnlyList<ItemBucket> items,
        IReadOnlyList<ConditionSpec> conditions)
    {
        // Check day-of-week gate.
        if (daysOfWeek is { Length: > 0 })
        {
            var allowed = daysOfWeek.Split(',').Select(d => int.Parse(d.Trim())).ToHashSet();
            if (!allowed.Contains(today))
            {
                return null;
            }
        }

        // TICKET_THRESHOLD keeps one winner for the whole policy; QUANTITY_ITEM keeps one per named
        // item. They are tracked separately because a Dictionary rejects a null key outright.
        Match? bestTicket = null;
        var bestByItem = new Dictionary<int, Match>();

        foreach (var c in conditions)
        {
            // Optional area scope.
            if (c.AreaId is { } areaId && areaId != ticketAreaId)
            {
                continue;
            }

            bool matched = discountType switch
            {
                DiscountType.TicketThreshold =>
                    c.ThresholdAmount is { } ta && ticketSubtotal >= ta,

                DiscountType.QuantityItem =>
                    c.ItemId is { } itemId && c.QuantityThreshold is { } qt
                    && items.Where(i => i.ItemId == itemId).Sum(i => i.TotalQuantity) >= qt,

                _ => false
            };

            if (!matched)
            {
                continue;
            }

            decimal effectiveAmount = GetEffectiveDiscountAmount(
                discountType, ticketSubtotal, items, c);

            if (discountType == DiscountType.TicketThreshold)
            {
                if (bestTicket is null || effectiveAmount > bestTicket.EffectiveAmount)
                {
                    bestTicket = new Match(null, c.ApplyType, c.DiscountValue, effectiveAmount);
                }

                continue;
            }

            // Tiered conditions on the same item both match; only the better one may count, or a
            // ladder would stack into a discount neither tier promised.
            int itemKey = c.ItemId!.Value;   // matching above already proved this is set
            if (!bestByItem.TryGetValue(itemKey, out Match? current)
                || effectiveAmount > current.EffectiveAmount)
            {
                bestByItem[itemKey] = new Match(itemKey, c.ApplyType, c.DiscountValue, effectiveAmount);
            }
        }

        if (bestTicket is not null)
        {
            return new Result([bestTicket], bestTicket.EffectiveAmount);
        }

        if (bestByItem.Count == 0)
        {
            return null;
        }

        var matches = bestByItem.Values.OrderBy(m => m.ItemId).ToList();
        return new Result(matches, matches.Sum(m => m.EffectiveAmount));
    }

    private static decimal GetEffectiveDiscountAmount(
        string discountType,
        decimal ticketSubtotal,
        IReadOnlyList<ItemBucket> items,
        ConditionSpec condition)
    {
        decimal baseAmount = discountType == DiscountType.TicketThreshold
            ? ticketSubtotal
            : items.Where(i => i.ItemId == condition.ItemId).Sum(i => i.TotalLineSubtotal);

        baseAmount = Math.Max(0m, baseAmount);
        decimal amount = condition.ApplyType == DiscountApplyType.Percent
            ? baseAmount * condition.DiscountValue / 100m
            : condition.DiscountValue;

        return Math.Clamp(amount, 0m, baseAmount);
    }
}
