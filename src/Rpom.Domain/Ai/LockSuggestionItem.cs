using Rpom.Domain.Menu;

namespace Rpom.Domain.Ai;

/// <summary>
///     Per-item recommendation row within a LockSuggestion — one candidate menu Item
///     competing for a scarce PrimaryIngredient, ranked by ValueDensity. OR ranks by
///     ValueDensity alone (InOrRecommendation); the LLM may re-rank with wider context
///     (InLlmRecommendation + AiReason). IsApproved is the staff's per-item override.
/// </summary>
public class LockSuggestionItem
{
    public long Id { get; set; }

    /// <summary>Parent suggestion. Cascade delete with suggestion.</summary>
    public long LockSuggestionId { get; set; }

    /// <summary>FK to Item — the sellable menu item being ranked.</summary>
    public int ItemId { get; set; }

    /// <summary>FK to Item — the scarce raw ingredient this item competes for.</summary>
    public int PrimaryIngredientId { get; set; }

    /// <summary>Revenue (or margin) per unit of PrimaryIngredient consumed — the OR ranking key.</summary>
    public decimal ValueDensity { get; set; }

    /// <summary>Projected consumption of PrimaryIngredient by this item through HorizonUntil.</summary>
    public decimal ProjectedConsumption { get; set; }

    /// <summary>This item's share of projected revenue among all competing items (0..1).</summary>
    public decimal RevenueShare { get; set; }

    /// <summary>true = OR baseline ranks this item as should-keep-selling (lock competitors instead).</summary>
    public bool InOrRecommendation { get; set; }

    /// <summary>true = LLM verdict agrees this item should keep selling.</summary>
    public bool InLlmRecommendation { get; set; }

    /// <summary>LLM's natural-language justification for this item's ranking. NULL if LLM unavailable.</summary>
    public string? AiReason { get; set; }

    /// <summary>Staff's per-item override decision. NULL = not yet reviewed.</summary>
    public bool? IsApproved { get; set; }

    /// <summary>Display order within the suggestion (rank by ValueDensity descending).</summary>
    public int SortOrder { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual LockSuggestion LockSuggestion { get; set; } = null!;
    public virtual Item Item { get; set; } = null!;
    public virtual Item PrimaryIngredient { get; set; } = null!;
}
