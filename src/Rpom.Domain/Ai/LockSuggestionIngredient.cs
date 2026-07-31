using Rpom.Domain.Menu;

namespace Rpom.Domain.Ai;

/// <summary>
///     Per-ingredient shortfall snapshot within a LockSuggestion — the raw OR input
///     ("Ingredient X can only make Qty Y more of its usable output before running out").
///     Weak entity — cannot exist without parent LockSuggestion.
/// </summary>
public class LockSuggestionIngredient
{
    public long Id { get; set; }

    /// <summary>Parent suggestion. Cascade delete with suggestion.</summary>
    public long LockSuggestionId { get; set; }

    /// <summary>FK to Item — the raw ingredient being tracked.</summary>
    public int IngredientId { get; set; }

    /// <summary>Current usable quantity in base UoM at computation time.</summary>
    public decimal UsableQty { get; set; }

    /// <summary>Quantity required to cover projected demand through HorizonUntil.</summary>
    public decimal RequiredQty { get; set; }

    /// <summary>RequiredQty − UsableQty when positive; 0 when supply covers demand.</summary>
    public decimal ShortfallQty { get; set; }

    public DateTime CreatedAt { get; set; }

    public virtual LockSuggestion LockSuggestion { get; set; } = null!;
    public virtual Item Ingredient { get; set; } = null!;
}
