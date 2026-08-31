using Rpom.Domain.Sales;

namespace Rpom.Application.Cashier.AddCartItem;

/// <summary>
///     Pure set-menu selection validator (no DB). Given the set menu's spec and the cashier's
///     selected details, enforces fixed-component presence, per-choice-category min/max on the
///     group's TOTAL selected quantity, per-modifier min/max quantity, and membership, then
///     computes the extra ChoicePricePerUnit
///     (Σ modifier ExtraPrice × qty). Components carry no extra price — the set base price covers them.
/// </summary>
public static class SetMenuValidator
{
    private static readonly ValidationResult Invalid = new(false, 0m);

    public static ValidationResult Validate(Spec spec, IReadOnlyList<Selection> selections)
    {
        // --- Main components ---
        var componentByItem = spec.Components.ToDictionary(c => c.ItemId);
        var selectedComponents = selections
            .Where(s => s.ComponentType == ComponentType.MainComponent)
            .ToList();

        // Submitted components must be real components of the set menu.
        if (selectedComponents.Any(s => !componentByItem.ContainsKey(s.ItemId)))
        {
            return Invalid;
        }

        // Every fixed component must be present.
        var selectedComponentIds = selectedComponents.Select(s => s.ItemId).ToHashSet();
        if (spec.Components.Any(c => c.IsFixed && !selectedComponentIds.Contains(c.ItemId)))
        {
            return Invalid;
        }

        // --- Choice categories / modifiers ---
        decimal choicePrice = 0m;
        var modifierSelections = selections
            .Where(s => s.ComponentType == ComponentType.Modifier)
            .ToList();

        // Every modifier selection must name a choice category belonging to the set menu.
        var ccById = spec.ChoiceCategories.ToDictionary(c => c.ChoiceCategoryId);
        if (modifierSelections.Any(s => s.ChoiceCategoryId is null || !ccById.ContainsKey(s.ChoiceCategoryId.Value)))
        {
            return Invalid;
        }

        var selByCc = modifierSelections.GroupBy(s => s.ChoiceCategoryId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (ChoiceCategorySpec cc in spec.ChoiceCategories)
        {
            List<Selection> sels = selByCc.GetValueOrDefault(cc.ChoiceCategoryId) ?? [];
            var modById = cc.Modifiers.ToDictionary(m => m.ItemId);

            // Aggregate quantity per modifier BEFORE any limit check: the same modifier can
            // arrive as several detail rows, so both the per-modifier bounds and the group total
            // must be judged on the full quantity rather than a partial running sum.
            var qtyByMod = new Dictionary<int, decimal>();
            foreach (Selection sel in sels)
            {
                if (!modById.ContainsKey(sel.ItemId))
                {
                    return Invalid; // not an option of this CC
                }

                qtyByMod[sel.ItemId] = qtyByMod.GetValueOrDefault(sel.ItemId, 0m) + sel.Quantity;
            }

            foreach ((int itemId, decimal totalQty) in qtyByMod)
            {
                ModifierSpec mod = modById[itemId];
                if (totalQty < mod.MinPerModifier || totalQty > mod.MaxPerModifier)
                {
                    return Invalid;
                }

                choicePrice += mod.ExtraPrice * totalQty;
            }

            // MinChoice/MaxChoice count the group's TOTAL QUANTITY — two portions of the same
            // option count as 2, not 1. Matches how the cashier sums quantity per group on screen.
            decimal chosenQty = qtyByMod.Values.Sum();
            if (chosenQty < cc.MinChoice)
            {
                return Invalid;
            }

            if (cc.MaxChoice is { } max && chosenQty > max)
            {
                return Invalid;
            }
        }

        return new ValidationResult(true, choicePrice);
    }

    public sealed record ComponentSpec(int ItemId, bool IsFixed);

    public sealed record ModifierSpec(int ItemId, int MinPerModifier, int MaxPerModifier, decimal ExtraPrice);

    public sealed record ChoiceCategorySpec(
        int ChoiceCategoryId,
        short MinChoice,
        short? MaxChoice,
        IReadOnlyList<ModifierSpec> Modifiers);

    public sealed record Spec(
        IReadOnlyList<ComponentSpec> Components,
        IReadOnlyList<ChoiceCategorySpec> ChoiceCategories);

    /// <summary>A submitted detail line: a main component or a chosen modifier.</summary>
    public sealed record Selection(int? ChoiceCategoryId, int ItemId, string ComponentType, decimal Quantity);

    public sealed record ValidationResult(bool IsValid, decimal ChoicePricePerUnit);
}
