using Rpom.Domain.Common;
using Rpom.Domain.Menu;

namespace Rpom.Domain.Operations;

/// <summary>
///     Khoá "hết hàng" một NGUYÊN LIỆU (material) ở phạm vi TOÀN HỆ THỐNG — không theo Area/Station
///     (kho dùng chung). Presence = locked; PK = ItemId. Khi khoá 1 nguyên liệu, các món HasRecipe dùng
///     nó (qua BomLine) bị khoá lây bằng dòng <see cref="ItemAreaLock"/> (IsIngredientLock=true).
/// </summary>
public class IngredientLock : Entity
{
    /// <summary>PK = FK to Item.Id (nguyên liệu bị khoá).</summary>
    public int ItemId { get; set; }

    public int LockedByStaffId { get; set; }
    public string? Note { get; set; }
    public DateTime LockedAt { get; set; }

    public virtual Item Item { get; set; } = null!;
}
