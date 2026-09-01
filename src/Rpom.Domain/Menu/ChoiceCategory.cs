using Rpom.Domain.Common;

namespace Rpom.Domain.Menu;

/// <summary>
///     Reusable group of modifier options (e.g. "Loại nước", "Mức độ cay", "Topping").
///     Attached to SET_MENU items via SetMenuDetail (DetailType = CHOICE_CATEGORY).
///     Modifier options are Items themselves, linked via the Modifier junction.
/// </summary>
public class ChoiceCategory : Entity
{
    public int Id { get; set; }
    public string Name { get; set; } = null!;
    public string? Note { get; set; }

    /// <summary>
    ///     Minimum TOTAL QUANTITY the customer must select from this group — two portions of the
    ///     same option count as 2, not 1. Must stay within reach of Σ MaxPerModifier.
    /// </summary>
    public short MinChoice { get; set; } = 1;

    /// <summary>Maximum total quantity; NULL = unlimited. When set, at least 1.</summary>
    public short? MaxChoice { get; set; }

    public long DisplayOrder { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public virtual ICollection<Modifier> Modifiers { get; set; } = new List<Modifier>();
}
