using Rpom.Application.DiscountPolicies;
using Rpom.Domain.Operations;

namespace Rpom.Application.Cashier.Pricing;

/// <summary>
///     Pure (no DB) resolver for the single attached discount policy. Given the policy shape
///     and the current ticket/line state, returns the effective discount percents — deriving
///     FIXED amounts into a percent against the current subtotal, re-checking conditions, and
///     capping at 100%. Returns Applies=false when the policy no longer qualifies, so callers
///     remove the discount. Does NOT select among policies.
/// </summary>
public static class DiscountResolver
{
    public sealed record PolicySpec(
        string DiscountType,
        string? DaysOfWeek,
        IReadOnlyList<DiscountEvaluator.ConditionSpec> Conditions);

    public sealed record Result(
        bool Applies,
        decimal TicketDiscountPercent,
        IReadOnlyDictionary<int, decimal> LineDiscountPercentByItem)
    {
        public static readonly Result None =
            new(false, 0m, new Dictionary<int, decimal>());
    }

    public static Result Resolve(
        PolicySpec policy,
        int today,
        decimal ticketSubtotal,
        int ticketAreaId,
        IReadOnlyList<DiscountEvaluator.ItemBucket> buckets)
    {
        DiscountEvaluator.Result? eval = DiscountEvaluator.Evaluate(
            policy.DiscountType, policy.DaysOfWeek, today,
            ticketSubtotal, ticketAreaId, buckets, policy.Conditions);

        if (eval is null)
        {
            return Result.None;
        }

        if (policy.DiscountType == DiscountType.TicketThreshold)
        {
            DiscountEvaluator.Match m = eval.Matches[0];
            decimal ticketPercent = m.ApplyType == DiscountApplyType.Percent
                ? m.DiscountValue
                : ticketSubtotal == 0m ? 0m : m.DiscountValue / ticketSubtotal * 100m;

            return new Result(true, Cap(ticketPercent), new Dictionary<int, decimal>());
        }

        var byItem = new Dictionary<int, decimal>();
        foreach (DiscountEvaluator.Match m in eval.Matches)
        {
            if (m.ItemId is not { } itemId)
            {
                continue;
            }

            decimal itemSubtotal = buckets
                .Where(b => b.ItemId == itemId)
                .Sum(b => b.TotalLineSubtotal);

            decimal percent = m.ApplyType == DiscountApplyType.Percent
                ? m.DiscountValue
                // A FIXED amount is derived against the item it names, not the whole bill, so two
                // items each carrying their own fixed amount stay independent.
                : itemSubtotal == 0m ? 0m : m.DiscountValue / itemSubtotal * 100m;

            byItem[itemId] = Cap(percent);
        }

        return new Result(true, 0m, byItem);
    }

    private static decimal Cap(decimal percent) => percent > 100m ? 100m : percent;
}
