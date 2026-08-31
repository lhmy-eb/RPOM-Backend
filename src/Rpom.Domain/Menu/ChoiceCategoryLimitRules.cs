using Rpom.Domain.Common;

namespace Rpom.Domain.Menu;

/// <summary>
///     Pure limit rules tying a ChoiceCategory's MinChoice/MaxChoice to its modifier rows.
///     Shared by SetModifiers (the modifier list changes) and UpdateChoiceCategory (the limits
///     change) so the same invariant is enforced from both sides — editing MaxChoice down must
///     fail for exactly the reasons that adding an oversized modifier would.
/// </summary>
public static class ChoiceCategoryLimitRules
{
    /// <summary>One modifier row as the rules see it. ItemName only ever words the error message.</summary>
    public sealed record Row(
        int ItemId,
        string ItemName,
        int MinPerModifier,
        int MaxPerModifier,
        bool IsActive);

    /// <summary>Returns the first violated rule, or null when the combination is coherent.</summary>
    public static Error? Validate(short minChoice, short? maxChoice, IReadOnlyList<Row> rows)
    {
        // Only switched-on modifiers take part in the group limits: GetMenu and AddCartItem both
        // filter IsActive, so a disabled row neither consumes the maximum nor helps reach the
        // minimum.
        var active = rows.Where(r => r.IsActive).ToList();

        if (maxChoice is { } max)
        {
            // A modifier's MaxPerModifier must not exceed the category's MaxChoice.
            // Otherwise the modifier could never be fully selected (blocked by MaxChoice).
            Row? overshoot = active.FirstOrDefault(r => r.MaxPerModifier > max);
            if (overshoot is not null)
            {
                return ChoiceCategoryErrors.MaxPerModifierExceedsMaxChoice(
                    overshoot.ItemName, overshoot.MaxPerModifier, max);
            }
        }

        // MinPerModifier must not exceed MaxPerModifier on the same modifier row. Judged on every
        // row, switched off included — a row whose own Min beats its own Max is incoherent data
        // that would start rejecting orders the moment the owner re-enables it.
        Row? inverted = rows.FirstOrDefault(r => r.MinPerModifier > r.MaxPerModifier);
        if (inverted is not null)
        {
            return ChoiceCategoryErrors.MinPerModifierExceedsMaxPerModifier(
                inverted.ItemName, inverted.MinPerModifier, inverted.MaxPerModifier);
        }

        if (maxChoice is { } maxForSum)
        {
            // Sum of MinPerModifier across active modifiers must not exceed MaxChoice.
            // Otherwise it's impossible to satisfy every modifier's minimum.
            long sumMin = active.Sum(r => (long)r.MinPerModifier);
            if (sumMin > maxForSum)
            {
                return ChoiceCategoryErrors.MinPerModifierSumExceedsMaxChoice(sumMin, maxForSum);
            }
        }

        // MinChoice counts total quantity, so the group can only reach it if the active modifiers
        // together allow at least that many units. With no modifiers at all the reachable total is
        // 0, which is what makes a required-but-empty group fail here rather than dead-end the
        // cashier at order time.
        if (minChoice > 0)
        {
            long reachable = active.Sum(r => (long)r.MaxPerModifier);
            if (reachable < minChoice)
            {
                return ChoiceCategoryErrors.MinChoiceUnreachable(reachable, minChoice);
            }
        }

        return null;
    }
}
